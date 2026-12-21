using AwAUI.Extensions.DependencyInjection;
using AwAUI.UI;

namespace AwAUI.Extensions.Hosting.UnitTests;

/// <summary>组件经 ServiceProviderContext 与 UseService / TryUseService 解析服务，以及子树作用域边界。</summary>
[Collection("Application")]
public partial class ComponentServiceTests
{
    public sealed class Greeting
    {
        public Greeting(string text) => Text = text;
        public string Text { get; }
    }

    public sealed class Session : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    sealed partial class Reader : Component
    {
        public readonly List<string?> Seen = new();
        public int Builds;

        protected override Node Build()
        {
            Builds++;
            Seen.Add(this.TryUseService<Greeting>(out var greeting) ? greeting.Text : null);
            return new Div();
        }
    }

    sealed partial class SessionReader : Component
    {
        public Session? Session;
        public Session? SessionAgain;
        public Greeting[] All = Array.Empty<Greeting>();

        protected override Node Build()
        {
            Session = this.UseService<Session>();
            SessionAgain = this.UseService<Session>();
            All = this.UseServices<Greeting>();
            return new Div();
        }
    }

    sealed partial class Switcher : Component
    {
        public readonly State<bool> UseSecond = new(false);
        public IServiceProvider First = null!;
        public IServiceProvider Second = null!;
        public Reader Reader = null!;

        protected override Node Build() =>
            ServiceProviderContext.Provide(UseSecond.Value ? Second : First, Reader);
    }

    sealed partial class Toggle : Component
    {
        public readonly State<bool> Show = new(true);
        public Node Content = null!;

        protected override Node Build() => Show.Value ? Content : new Div();
    }

    static AwAuiServiceProvider Build(string text) =>
        new AwAuiServiceCollection()
            .AddSingleton(new Greeting(text))
            .AddScoped<Session>()
            .BuildServiceProvider();

    [Fact]
    public void Component_resolves_service_from_ancestor_boundary()
    {
        using var services = Build("hi");
        var reader = new Reader();
        var root = new UIRoot();
        root.Mount(ServiceProviderContext.Provide(services, reader));
        root.RunUntilIdle();

        Assert.Equal(new[] { "hi" }, reader.Seen);
        Assert.True(ServiceProviderContext.TryGet(reader, out var found));
        Assert.Same(services, found);
        Assert.Same(services, reader.UseServiceProvider());
        Assert.Equal("hi", reader.UseService<Greeting>().Text);
    }

    [Fact]
    public void Without_provider_try_returns_false_and_use_throws()
    {
        var reader = new Reader();
        var root = new UIRoot();
        root.Mount(reader);
        root.RunUntilIdle();

        Assert.Equal(new string?[] { null }, reader.Seen);
        Assert.False(reader.TryUseServiceProvider(out _));
        var ex = Assert.Throws<InvalidOperationException>(() => reader.UseService<Greeting>());
        Assert.Contains("No IServiceProvider", ex.Message);
    }

    [Fact]
    public void Unregistered_service_throws_with_type_name()
    {
        using var services = new AwAuiServiceCollection().BuildServiceProvider();
        var reader = new Reader();
        var root = new UIRoot();
        root.Mount(ServiceProviderContext.Provide(services, reader));
        root.RunUntilIdle();

        Assert.False(reader.TryUseService<Greeting>(out _));
        var ex = Assert.Throws<InvalidOperationException>(() => reader.UseService<Greeting>());
        Assert.Contains(nameof(Greeting), ex.Message);
    }

    [Fact]
    public void Nearest_boundary_wins()
    {
        using var outer = Build("outer");
        using var inner = Build("inner");
        var reader = new Reader();
        var root = new UIRoot();
        root.Mount(ServiceProviderContext.Provide(outer, ServiceProviderContext.Provide(inner, reader)));
        root.RunUntilIdle();
        Assert.Equal(new[] { "inner" }, reader.Seen);
    }

    [Fact]
    public void Replacing_the_provided_container_rebuilds_readers()
    {
        using var first = Build("first");
        using var second = Build("second");
        var switcher = new Switcher { First = first, Second = second, Reader = new Reader() };
        var root = new UIRoot();
        root.Mount(switcher);
        root.RunUntilIdle();
        Assert.Equal(new[] { "first" }, switcher.Reader.Seen);

        switcher.UseSecond.Value = true;
        root.RunUntilIdle();
        Assert.Equal("second", switcher.Reader.Seen[^1]);
    }

    [Fact]
    public void Scope_boundary_creates_scope_per_subtree_and_disposes_on_unmount()
    {
        using var services = Build("hi");
        var a = new SessionReader();
        var b = new SessionReader();
        var toggle = new Toggle { Content = ServiceProviderContext.ProvideScope(a) };
        var root = new UIRoot();
        root.Mount(ServiceProviderContext.Provide(services, new Div { Children = { toggle, ServiceProviderContext.ProvideScope(b) } }));
        root.RunUntilIdle();

        Assert.NotNull(a.Session);
        Assert.Same(a.Session, a.SessionAgain);
        Assert.NotSame(a.Session, b.Session);
        Assert.Equal("hi", Assert.Single(a.All).Text);

        toggle.Show.Value = false;
        root.RunUntilIdle();
        Assert.True(a.Session!.Disposed);
        Assert.False(b.Session!.Disposed);
    }

    [Fact]
    public void Custom_scope_factory_is_used_for_external_containers()
    {
        using var services = Build("hi");
        IServiceProvider? parentSeen = null;
        var reader = new SessionReader();
        var root = new UIRoot();
        root.Mount(ServiceProviderContext.Provide(new ForwardingProvider(services),
            ServiceProviderContext.ProvideScope(reader, parent =>
            {
                parentSeen = parent;
                return services.CreateScope();
            })));
        root.RunUntilIdle();

        Assert.IsType<ForwardingProvider>(parentSeen);
        Assert.NotNull(reader.Session);
    }

    [Fact]
    public void Default_scope_boundary_rejects_external_containers()
    {
        using var services = Build("hi");
        var root = new UIRoot();
        var ex = Record.Exception(() =>
        {
            root.Mount(ServiceProviderContext.Provide(new ForwardingProvider(services), ServiceProviderContext.ProvideScope(new Div())));
            root.RunUntilIdle();
        });
        Assert.NotNull(ex);
        Assert.Contains("scope factory", ex!.ToString());
    }

    /// <summary>模拟外部容器（非内置 AwAuiServiceProvider）。</summary>
    sealed class ForwardingProvider : IServiceProvider
    {
        readonly IServiceProvider _inner;
        public ForwardingProvider(IServiceProvider inner) => _inner = inner;
        public object? GetService(Type serviceType) => _inner.GetService(serviceType);
    }
}
