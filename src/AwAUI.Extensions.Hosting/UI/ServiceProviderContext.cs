using System;
using AwAUI.Extensions.DependencyInjection;
using AwAUI.UI;

namespace AwAUI.Extensions.Hosting;

/// <summary>
/// 组件树中的 <see cref="IServiceProvider"/> 上下文（design/59 §3，D99；Issue #54 极速路径）。
/// <para>
/// 组件解析服务时按以下顺序查找容器：
/// <list type="number">
/// <item>最近的祖先（含自身）<see cref="ServiceProviderBoundary"/> / <see cref="ServiceScopeBoundary"/>（<see cref="Provide"/> / <see cref="ProvideScope(Node)"/> 产生）；</item>
/// <item>组件所在 <see cref="UIHost"/> 上 <see cref="Attach(UIHost, IServiceProvider)"/> 的容器（桌面集成为每个窗口宿主附加）；</item>
/// <item><see cref="Application.Current"/> 上 <see cref="Attach(Application, IServiceProvider)"/> 的容器（应用级默认）。</item>
/// </list>
/// 容器引用直接保存在 <see cref="UIHost"/> 与 <see cref="Application"/> 的内部字段中，零散列/弱表开销，并在变更时递增全局代次以刷新 <c>@inject</c> / <c>[Inject]</c> 缓存。
/// </para>
/// </summary>
public static class ServiceProviderContext
{
    /// <summary>向 <paramref name="child"/> 子树提供 <paramref name="services"/>；替换为另一个容器时，读取它的后代组件自动重建。</summary>
    public static Node Provide(IServiceProvider services, Node child) => new ServiceProviderBoundary
    {
        Services = services ?? throw new ArgumentNullException(nameof(services)),
        Child = child ?? throw new ArgumentNullException(nameof(child)),
    };

    /// <summary>
    /// 为 <paramref name="child"/> 子树创建一个独立作用域（首次构建时从上层容器创建，卸载时释放）。
    /// 上层容器必须是内置 <see cref="AwAuiServiceProvider"/>；外部容器请使用 <see cref="ProvideScope(Node, Func{IServiceProvider, IServiceProvider})"/>。
    /// </summary>
    public static Node ProvideScope(Node child) => new ServiceScopeBoundary
    {
        Child = child ?? throw new ArgumentNullException(nameof(child)),
    };

    /// <summary>
    /// 为 <paramref name="child"/> 子树创建自定义作用域：<paramref name="createScope"/> 接收上层容器并返回作用域容器；
    /// 返回值实现 <see cref="IDisposable"/> / <see cref="IAsyncDisposable"/> 时随卸载释放。
    /// 例如 <c>Microsoft.Extensions.DependencyInjection</c>：<c>sp =&gt; sp.CreateScope().ServiceProvider</c>（作用域容器即作用域本身）。
    /// </summary>
    public static Node ProvideScope(Node child, Func<IServiceProvider, IServiceProvider> createScope) => new ServiceScopeBoundary
    {
        Child = child ?? throw new ArgumentNullException(nameof(child)),
        ScopeFactory = createScope ?? throw new ArgumentNullException(nameof(createScope)),
    };

    /// <summary>把 <paramref name="services"/> 设为 <paramref name="application"/> 的应用级容器（覆盖之前的值）。</summary>
    public static void Attach(Application application, IServiceProvider services)
    {
        if (application is null) throw new ArgumentNullException(nameof(application));
        if (services is null) throw new ArgumentNullException(nameof(services));
        application.SetServices(services);
    }

    /// <summary>移除 <paramref name="application"/> 的应用级容器。</summary>
    public static bool Detach(Application application)
    {
        if (application is null) throw new ArgumentNullException(nameof(application));
        if (application._services is null) return false;
        application.SetServices(null);
        return true;
    }

    /// <summary>读取 <paramref name="application"/> 的应用级容器。</summary>
    public static bool TryGet(Application application, out IServiceProvider services)
    {
        if (application is null) throw new ArgumentNullException(nameof(application));
        if (application._services is { } found)
        {
            services = found;
            return true;
        }
        services = null!;
        return false;
    }

    /// <summary>把 <paramref name="services"/> 设为窗口宿主 <paramref name="host"/> 的容器（覆盖之前的值）。</summary>
    public static void Attach(UIHost host, IServiceProvider services)
    {
        if (host is null) throw new ArgumentNullException(nameof(host));
        if (services is null) throw new ArgumentNullException(nameof(services));
        host.SetServices(services);
    }

    /// <summary>移除窗口宿主 <paramref name="host"/> 的容器。</summary>
    public static bool Detach(UIHost host)
    {
        if (host is null) throw new ArgumentNullException(nameof(host));
        if (host._services is null) return false;
        host.SetServices(null);
        return true;
    }

    /// <summary>读取窗口宿主 <paramref name="host"/> 的容器。</summary>
    public static bool TryGet(UIHost host, out IServiceProvider services)
    {
        if (host is null) throw new ArgumentNullException(nameof(host));
        if (host._services is { } found)
        {
            services = found;
            return true;
        }
        services = null!;
        return false;
    }

    /// <summary>按"祖先边界 → 窗口宿主 → 当前应用"的顺序查找 <paramref name="component"/> 可用的容器。</summary>
    public static bool TryGet(Component component, out IServiceProvider services)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        return TryResolve(component, component.Root, out services);
    }

    /// <summary>查找 <paramref name="component"/> 可用的容器；找不到时抛出 <see cref="InvalidOperationException"/>。</summary>
    public static IServiceProvider Get(Component component)
    {
        if (TryGet(component, out var services)) return services;
        throw new InvalidOperationException(
            "No IServiceProvider is available to component '" + component.GetType().Name + "'. Wrap the subtree with ServiceProviderContext.Provide(...), " +
            "attach one to the UIHost / Application with ServiceProviderContext.Attach(...), or start the desktop app with AwAppBuilder.UseServiceProvider(...) / UseHosting(...) and RunHosted<TApp>().");
    }

    /// <summary>从 <paramref name="start"/>（含）沿祖先链查找边界，再回落到宿主与应用。</summary>
    internal static bool TryResolve(Component? start, UIRoot? root, out IServiceProvider services)
    {
        if (root is null || root._serviceBoundaryCount > 0)
        {
            for (var c = start; c is not null; c = c.ParentComponent)
            {
                if (c is ServiceProviderBoundary boundary && boundary.Current is { } provided)
                {
                    services = provided;
                    return true;
                }
                if (c is ServiceScopeBoundary scope && scope.Current is { } scoped)
                {
                    services = scoped;
                    return true;
                }
            }
        }

        if (root?.Host?._services is { } hostServices)
        {
            services = hostServices;
            return true;
        }

        if (Application.Current?._services is { } appServices)
        {
            services = appServices;
            return true;
        }

        services = null!;
        return false;
    }
}

/// <summary>
/// 向子树提供 <see cref="IServiceProvider"/> 的边界组件（<see cref="ServiceProviderContext.Provide"/> 产生；也可在 <c>.awaui</c> 中直接使用）。
/// 容器保存在 State 中：后代在 <c>Build()</c> 中解析服务时登记依赖，<see cref="Services"/> 换成另一个容器时只重建这些后代。
/// </summary>
public sealed class ServiceProviderBoundary : Component, IServiceProviderBoundary
{
    State<IServiceProvider?>? _cell;

    /// <summary>提供给子树的容器；为 null 时子树继续向上查找。</summary>
    public IServiceProvider? Services { get; set; }

    /// <summary>接收容器的子树。</summary>
    public Node? Child { get; set; }

    /// <summary>当前提供的容器（读取会在构建中的组件上登记依赖）。</summary>
    internal IServiceProvider? Current => _cell is { } cell ? cell.Value : Services;

    IServiceProvider? IServiceProviderBoundary.CurrentServices => _cell is { } cell ? cell.Peek() : Services;

    ReactiveCell? IServiceProviderBoundary.BoundaryCell => _cell;

    /// <inheritdoc />
    protected override Node Build()
    {
        _cell ??= new State<IServiceProvider?>(Services);
        return Child ?? new Fragment();
    }

    /// <inheritdoc />
    protected override bool PropsEqual(Component other)
    {
        var o = (ServiceProviderBoundary)other;
        return ReferenceEquals(Services, o.Services) && ReferenceEquals(Child, o.Child);
    }

    /// <inheritdoc />
    protected override void AdoptProps(Component other)
    {
        var o = (ServiceProviderBoundary)other;
        bool changed = !ReferenceEquals(Services, o.Services);
        Services = o.Services;
        Child = o.Child;
        if (_cell is not null) _cell.Value = o.Services;
        if (changed) ServiceProviderRegistry.BumpGeneration();
    }
}

/// <summary>
/// 为子树创建独立服务作用域的边界组件（<see cref="ServiceProviderContext.ProvideScope(Node)"/> 产生）：
/// 首次构建时从上层容器创建作用域，卸载时释放；同一实例再次挂载时重新创建。
/// </summary>
public sealed class ServiceScopeBoundary : Component, IServiceProviderBoundary
{
    IServiceProvider? _scope;

    /// <summary>接收作用域的子树。</summary>
    public Node? Child { get; set; }

    /// <summary>自定义作用域工厂（接收上层容器）；为 null 时要求上层是内置 <see cref="AwAuiServiceProvider"/> 并调用其 <see cref="AwAuiServiceProvider.CreateScope"/>。</summary>
    public Func<IServiceProvider, IServiceProvider>? ScopeFactory { get; set; }

    /// <summary>当前作用域容器；未挂载时为 null。</summary>
    internal IServiceProvider? Current => _scope;

    IServiceProvider? IServiceProviderBoundary.CurrentServices => _scope;

    ReactiveCell? IServiceProviderBoundary.BoundaryCell => null;

    /// <inheritdoc />
    protected override Node Build()
    {
        EnsureScope();
        return Child ?? new Fragment();
    }

    /// <inheritdoc />
    protected override void OnMount() => EnsureScope();

    /// <inheritdoc />
    protected override void OnUnmount()
    {
        var scope = _scope;
        _scope = null;
        if (scope is IDisposable disposable) disposable.Dispose();
        else if (scope is IAsyncDisposable asyncDisposable) _ = asyncDisposable.DisposeAsync().AsTask();
    }

    void EnsureScope()
    {
        if (_scope is not null) return;
        if (!ServiceProviderContext.TryResolve(ParentComponent, Root, out var parent))
            throw new InvalidOperationException("ServiceScopeBoundary requires an IServiceProvider from an ancestor, the UIHost or the Application.");
        if (ScopeFactory is { } factory)
        {
            _scope = factory(parent) ?? throw new InvalidOperationException("The scope factory returned null.");
            return;
        }
        if (parent is not AwAuiServiceProvider builtIn)
            throw new InvalidOperationException(
                "ServiceScopeBoundary can only create scopes from the built-in AwAuiServiceProvider; pass a scope factory for '" + parent.GetType().FullName + "'.");
        _scope = builtIn.CreateScope();
    }

    /// <inheritdoc />
    protected override bool PropsEqual(Component other)
    {
        var o = (ServiceScopeBoundary)other;
        return ReferenceEquals(Child, o.Child) && ReferenceEquals(ScopeFactory, o.ScopeFactory);
    }

    /// <inheritdoc />
    protected override void AdoptProps(Component other)
    {
        var o = (ServiceScopeBoundary)other;
        Child = o.Child;
        ScopeFactory = o.ScopeFactory;
    }
}
