using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.UI;

namespace AwAUI.Router;

/// <summary>页面组件同步工厂。</summary>
public delegate Component RouteComponentFactory(RouteContext context);

/// <summary>页面组件异步懒加载工厂。</summary>
public delegate ValueTask<Component> AsyncRouteComponentFactory(RouteContext context, CancellationToken cancellationToken);

/// <summary>路由错误回退组件工厂。</summary>
public delegate Component RouteErrorComponentFactory(RouteErrorContext context);

/// <summary>
/// 统一路由树节点封闭基类（C# 15 <c>closed</c> 类）：配置式路由与文件式路由均编译为同一棵 <see cref="RouteNode"/> 树。
/// </summary>
public closed class RouteNode
{
    protected RouteNode(
        string id,
        string? name,
        RouteMeta meta,
        IReadOnlyList<RouteGuardHandler> guards,
        Func<RouteContext, Component>? loadingBuilder,
        RouteErrorComponentFactory? errorBuilder)
    {
        Id = id;
        Name = name;
        Meta = meta;
        Guards = guards;
        LoadingBuilder = loadingBuilder;
        ErrorBuilder = errorBuilder;
    }

    /// <summary>节点在路由树中的稳定唯一标识（用于布局壳复用与动态移除）。</summary>
    public string Id { get; }

    /// <summary>可选唯一路由名。</summary>
    public string? Name { get; }

    /// <summary>节点元数据。</summary>
    public RouteMeta Meta { get; }

    /// <summary>节点级进入守卫列表。</summary>
    public IReadOnlyList<RouteGuardHandler> Guards { get; }

    /// <summary>异步页面懒加载期间的占位组件工厂（可由子路由继承）。</summary>
    public Func<RouteContext, Component>? LoadingBuilder { get; }

    /// <summary>路由加载或守卫错误时的回退组件工厂（可由子路由继承）。</summary>
    public RouteErrorComponentFactory? ErrorBuilder { get; }
}

/// <summary>页面路由节点（叶子或带子路由的页面）。</summary>
public sealed class PageRoute : RouteNode
{
    internal PageRoute(
        string id,
        string path,
        string? name,
        RouteComponentFactory? syncFactory,
        AsyncRouteComponentFactory? asyncFactory,
        RouteMeta meta,
        IReadOnlyList<RouteGuardHandler> guards,
        RouteRedirectHandler? redirect,
        bool permanentRedirect,
        bool keepAlive,
        bool reuseOnParamChange,
        Func<RouteContext, Component>? loadingBuilder,
        RouteErrorComponentFactory? errorBuilder,
        IReadOnlyList<RouteNode> children)
        : base(id, name, meta, guards, loadingBuilder, errorBuilder)
    {
        Path = path;
        SyncFactory = syncFactory;
        AsyncFactory = asyncFactory;
        Redirect = redirect;
        PermanentRedirect = permanentRedirect;
        KeepAlive = keepAlive;
        ReuseOnParamChange = reuseOnParamChange;
        Children = children;
    }

    /// <summary>相对或绝对路径模板。</summary>
    public string Path { get; }

    /// <summary>同步组件工厂；异步懒加载页面为 null。</summary>
    public RouteComponentFactory? SyncFactory { get; }

    /// <summary>异步懒加载组件工厂；同步页面为 null。</summary>
    public AsyncRouteComponentFactory? AsyncFactory { get; }

    /// <summary>是否为异步懒加载页面。</summary>
    public bool IsLazy => AsyncFactory is not null;

    /// <summary>可选动态重定向处理器。</summary>
    public RouteRedirectHandler? Redirect { get; }

    /// <summary>重定向是否标记为永久。</summary>
    public bool PermanentRedirect { get; }

    /// <summary>是否希望缓存实例。</summary>
    public bool KeepAlive { get; }

    /// <summary>同路由仅参数或查询变化时（如 <c>/users/1</c> → <c>/users/2</c>）是否复用同一组件实例并回调 <c>OnRouteUpdate</c>。</summary>
    public bool ReuseOnParamChange { get; }

    /// <summary>嵌套子路由。</summary>
    public IReadOnlyList<RouteNode> Children { get; }
}

/// <summary>嵌套布局壳节点：承载公共导航栏/侧边栏/底栏，内部通过 <see cref="RouterOutlet"/> 渲染子路由。</summary>
public sealed class ShellRoute : RouteNode
{
    internal ShellRoute(
        string id,
        string? pathPrefix,
        string? name,
        RouteComponentFactory? syncFactory,
        AsyncRouteComponentFactory? asyncFactory,
        RouteMeta meta,
        IReadOnlyList<RouteGuardHandler> guards,
        Func<RouteContext, Component>? loadingBuilder,
        RouteErrorComponentFactory? errorBuilder,
        IReadOnlyList<RouteNode> children)
        : base(id, name, meta, guards, loadingBuilder, errorBuilder)
    {
        PathPrefix = pathPrefix;
        SyncFactory = syncFactory;
        AsyncFactory = asyncFactory;
        Children = children;
    }

    /// <summary>可选路径前缀；null 或空表示纯布局分组壳，不影响子路由 URL。</summary>
    public string? PathPrefix { get; }

    public RouteComponentFactory? SyncFactory { get; }

    public AsyncRouteComponentFactory? AsyncFactory { get; }

    public IReadOnlyList<RouteNode> Children { get; }
}

/// <summary>多分支状态保持布局壳中的一个独立分支（如单个底部 Tab 及其独立导航栈）。</summary>
public sealed class StatefulShellBranch
{
    internal StatefulShellBranch(
        string id,
        string? initialLocation,
        RouteMeta meta,
        IReadOnlyList<RouteNode> routes)
    {
        Id = id;
        InitialLocation = initialLocation;
        Meta = meta;
        Routes = routes;
    }

    /// <summary>分支唯一标识。</summary>
    public string Id { get; }

    /// <summary>首次切换到该分支时的默认路径；null 时取分支内第一个叶子页面路径。</summary>
    public string? InitialLocation { get; }

    /// <summary>分支元数据（可用于生成 Tab 标题/图标）。</summary>
    public RouteMeta Meta { get; }

    /// <summary>归属该分支的子路由集合。</summary>
    public IReadOnlyList<RouteNode> Routes { get; }
}

/// <summary>
/// 多分支状态保持布局壳（类比 <c>go_router</c> 的 <c>StatefulShellRoute.indexedStack</c>）：
/// 各分支切换时非活跃分支组件树以 <c>display:none</c> + <c>inert</c> 保持挂载，保留各自的表单输入与滚动位置。
/// </summary>
public sealed class StatefulShellRoute : RouteNode
{
    internal StatefulShellRoute(
        string id,
        string? pathPrefix,
        string? name,
        RouteComponentFactory factory,
        RouteMeta meta,
        IReadOnlyList<RouteGuardHandler> guards,
        Func<RouteContext, Component>? loadingBuilder,
        RouteErrorComponentFactory? errorBuilder,
        IReadOnlyList<StatefulShellBranch> branches)
        : base(id, name, meta, guards, loadingBuilder, errorBuilder)
    {
        PathPrefix = pathPrefix;
        Factory = factory;
        Branches = branches;
    }

    public string? PathPrefix { get; }

    public RouteComponentFactory Factory { get; }

    public IReadOnlyList<StatefulShellBranch> Branches { get; }
}

/// <summary>纯重定向路由节点。</summary>
public sealed class RedirectRoute : RouteNode
{
    internal RedirectRoute(
        string id,
        string fromPath,
        string? name,
        RouteRedirectHandler targetResolver,
        bool permanent,
        RouteMeta meta,
        IReadOnlyList<RouteGuardHandler> guards)
        : base(id, name, meta, guards, null, null)
    {
        FromPath = fromPath;
        TargetResolver = targetResolver;
        Permanent = permanent;
    }

    public string FromPath { get; }

    public RouteRedirectHandler TargetResolver { get; }

    /// <summary>true 表示永久重定向，false 表示临时重定向。</summary>
    public bool Permanent { get; }
}

/// <summary>404 兜底路由节点（作用域覆盖同级及其子路由）。</summary>
public sealed class FallbackRoute : RouteNode
{
    internal FallbackRoute(
        string id,
        string? name,
        RouteComponentFactory? syncFactory,
        AsyncRouteComponentFactory? asyncFactory,
        RouteMeta meta)
        : base(id, name, meta, Array.Empty<RouteGuardHandler>(), null, null)
    {
        SyncFactory = syncFactory;
        AsyncFactory = asyncFactory;
    }

    public RouteComponentFactory? SyncFactory { get; }

    public AsyncRouteComponentFactory? AsyncFactory { get; }
}
