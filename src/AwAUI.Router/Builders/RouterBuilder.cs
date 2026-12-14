using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.UI;

namespace AwAUI.Router;

/// <summary>路由树配置节点的可变构建器基类：供配置式路由手写，也供文件式路由生成器产出后由用户二次修改。</summary>
public abstract class RouteContainerBuilder
{
    int _autoId;

    internal List<RouteNodeBuilder> Children { get; } = new();

    internal string NextAutoId(string prefix) => prefix + "_" + (++_autoId).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>注册无参页面组件。</summary>
    public PageRouteBuilder Page<TPage>(
        string path,
        string? name = null,
        RouteMeta? meta = null,
        Action<PageRouteBuilder>? configure = null)
        where TPage : Component, new()
        => Page(path, static _ => new TPage(), name, meta, configure);

    /// <summary>注册带工厂函数的同步页面组件。</summary>
    public PageRouteBuilder Page(
        string path,
        RouteComponentFactory factory,
        string? name = null,
        RouteMeta? meta = null,
        Action<PageRouteBuilder>? configure = null)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        var builder = new PageRouteBuilder(NextAutoId("page"), path, factory, null)
        {
            Name = name,
            Meta = meta ?? RouteMeta.Empty,
        };
        configure?.Invoke(builder);
        Children.Add(builder);
        return builder;
    }

    /// <summary>注册异步懒加载页面组件（支持代码分割/按需资源加载）。</summary>
    public PageRouteBuilder LazyPage(
        string path,
        AsyncRouteComponentFactory asyncFactory,
        string? name = null,
        RouteMeta? meta = null,
        Action<PageRouteBuilder>? configure = null)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (asyncFactory is null) throw new ArgumentNullException(nameof(asyncFactory));
        var builder = new PageRouteBuilder(NextAutoId("lazy"), path, null, asyncFactory)
        {
            Name = name,
            Meta = meta ?? RouteMeta.Empty,
        };
        configure?.Invoke(builder);
        Children.Add(builder);
        return builder;
    }

    /// <summary>注册嵌套布局壳（子路由在布局组件中的 <see cref="RouterOutlet"/> 渲染）。</summary>
    public ShellRouteBuilder Shell<TLayout>(
        Action<ShellRouteBuilder> configure,
        string? pathPrefix = null,
        string? name = null,
        RouteMeta? meta = null)
        where TLayout : Component, new()
        => Shell(static _ => new TLayout(), configure, pathPrefix, name, meta);

    /// <summary>注册带工厂函数的嵌套布局壳。</summary>
    public ShellRouteBuilder Shell(
        RouteComponentFactory factory,
        Action<ShellRouteBuilder> configure,
        string? pathPrefix = null,
        string? name = null,
        RouteMeta? meta = null)
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        var builder = new ShellRouteBuilder(NextAutoId("shell"), pathPrefix, factory, null)
        {
            Name = name,
            Meta = meta ?? RouteMeta.Empty,
        };
        configure(builder);
        Children.Add(builder);
        return builder;
    }

    /// <summary>注册多分支状态保持布局壳（每个 Tab/分支保留独立页面状态与滚动位置）。</summary>
    public StatefulShellRouteBuilder StatefulShell<TLayout>(
        Action<StatefulShellRouteBuilder> configure,
        string? pathPrefix = null,
        string? name = null,
        RouteMeta? meta = null)
        where TLayout : Component, new()
        => StatefulShell(static _ => new TLayout(), configure, pathPrefix, name, meta);

    /// <summary>注册带工厂函数的多分支状态保持布局壳。</summary>
    public StatefulShellRouteBuilder StatefulShell(
        RouteComponentFactory factory,
        Action<StatefulShellRouteBuilder> configure,
        string? pathPrefix = null,
        string? name = null,
        RouteMeta? meta = null)
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        var builder = new StatefulShellRouteBuilder(NextAutoId("stateful_shell"), pathPrefix, factory)
        {
            Name = name,
            Meta = meta ?? RouteMeta.Empty,
        };
        configure(builder);
        Children.Add(builder);
        return builder;
    }

    /// <summary>注册静态重定向规则。</summary>
    public RedirectRouteBuilder Redirect(string fromPath, string targetLocation, bool permanent = false, string? name = null)
    {
        if (fromPath is null) throw new ArgumentNullException(nameof(fromPath));
        if (string.IsNullOrWhiteSpace(targetLocation)) throw new ArgumentException("Redirect target cannot be null or empty.", nameof(targetLocation));
        return Redirect(fromPath, (_, _) => new ValueTask<string?>(targetLocation), permanent, name);
    }

    /// <summary>注册同步动态重定向规则（返回 null 表示不重定向）。</summary>
    public RedirectRouteBuilder Redirect(string fromPath, Func<RouteGuardContext, string?> resolver, bool permanent = false, string? name = null)
    {
        if (resolver is null) throw new ArgumentNullException(nameof(resolver));
        return Redirect(fromPath, (ctx, _) => new ValueTask<string?>(resolver(ctx)), permanent, name);
    }

    /// <summary>注册异步动态重定向规则。</summary>
    public RedirectRouteBuilder Redirect(string fromPath, RouteRedirectHandler resolver, bool permanent = false, string? name = null)
    {
        if (fromPath is null) throw new ArgumentNullException(nameof(fromPath));
        if (resolver is null) throw new ArgumentNullException(nameof(resolver));
        var builder = new RedirectRouteBuilder(NextAutoId("redirect"), fromPath, resolver, permanent)
        {
            Name = name,
        };
        Children.Add(builder);
        return builder;
    }

    /// <summary>注册当前作用域的 404 兜底页面。</summary>
    public FallbackRouteBuilder NotFound<TPage>(RouteMeta? meta = null)
        where TPage : Component, new()
        => NotFound(static _ => new TPage(), meta);

    /// <summary>注册带工厂函数的当前作用域 404 兜底页面。</summary>
    public FallbackRouteBuilder NotFound(RouteComponentFactory factory, RouteMeta? meta = null)
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        var builder = new FallbackRouteBuilder(NextAutoId("fallback"), factory, null)
        {
            Meta = meta ?? RouteMeta.Empty,
        };
        Children.Add(builder);
        return builder;
    }

    /// <summary>按名称递归查找已注册的页面构建器（便于对文件式生成结果做二次定制）。</summary>
    public PageRouteBuilder? FindPageByName(string name)
    {
        for (int i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (child is PageRouteBuilder p)
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
                var nested = p.FindPageByName(name);
                if (nested is not null) return nested;
            }
            else if (child is ShellRouteBuilder s)
            {
                var nested = s.FindPageByName(name);
                if (nested is not null) return nested;
            }
            else if (child is StatefulShellRouteBuilder ss)
            {
                for (int b = 0; b < ss.Branches.Count; b++)
                {
                    var nested = ss.Branches[b].FindPageByName(name);
                    if (nested is not null) return nested;
                }
            }
        }
        return null;
    }

    /// <summary>按路径模板递归查找已注册的页面构建器。</summary>
    public PageRouteBuilder? FindPageByPath(string path)
    {
        string normalized = RouteLocation.NormalizePath(path);
        return FindPageByPathCore(normalized, "/");
    }

    PageRouteBuilder? FindPageByPathCore(string targetNormalized, string prefix)
    {
        for (int i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (child is PageRouteBuilder p)
            {
                string full = p.Path.StartsWith("/", StringComparison.Ordinal)
                    ? RouteLocation.NormalizePath(p.Path)
                    : RouteLocation.CombinePaths(prefix, p.Path);
                if (string.Equals(full, targetNormalized, StringComparison.OrdinalIgnoreCase)) return p;
                var nested = p.FindPageByPathCore(targetNormalized, full);
                if (nested is not null) return nested;
            }
            else if (child is ShellRouteBuilder s)
            {
                string nextPrefix = string.IsNullOrWhiteSpace(s.PathPrefix)
                    ? prefix
                    : (s.PathPrefix!.StartsWith("/", StringComparison.Ordinal)
                        ? RouteLocation.NormalizePath(s.PathPrefix)
                        : RouteLocation.CombinePaths(prefix, s.PathPrefix));
                var nested = s.FindPageByPathCore(targetNormalized, nextPrefix);
                if (nested is not null) return nested;
            }
            else if (child is StatefulShellRouteBuilder ss)
            {
                string nextPrefix = string.IsNullOrWhiteSpace(ss.PathPrefix)
                    ? prefix
                    : (ss.PathPrefix!.StartsWith("/", StringComparison.Ordinal)
                        ? RouteLocation.NormalizePath(ss.PathPrefix)
                        : RouteLocation.CombinePaths(prefix, ss.PathPrefix));
                for (int b = 0; b < ss.Branches.Count; b++)
                {
                    var nested = ss.Branches[b].FindPageByPathCore(targetNormalized, nextPrefix);
                    if (nested is not null) return nested;
                }
            }
        }
        return null;
    }

    /// <summary>按路由名递归移除节点；返回是否找到并移除。</summary>
    public bool RemoveByName(string name)
    {
        for (int i = Children.Count - 1; i >= 0; i--)
        {
            var child = Children[i];
            if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                Children.RemoveAt(i);
                return true;
            }
            if (child is RouteContainerBuilder container && container.RemoveByName(name))
                return true;
            if (child is StatefulShellRouteBuilder ss)
            {
                for (int b = 0; b < ss.Branches.Count; b++)
                    if (ss.Branches[b].RemoveByName(name))
                        return true;
            }
        }
        return false;
    }

    internal RouteNode[] BuildChildren()
    {
        if (Children.Count == 0) return Array.Empty<RouteNode>();
        var arr = new RouteNode[Children.Count];
        for (int i = 0; i < Children.Count; i++)
            arr[i] = Children[i].BuildNode();
        return arr;
    }
}

/// <summary>单个路由节点的可变构建器基类。</summary>
public abstract class RouteNodeBuilder : RouteContainerBuilder
{
    protected RouteNodeBuilder(string id) => Id = id;

    public string Id { get; set; }

    public string? Name { get; set; }

    public RouteMeta Meta { get; set; } = RouteMeta.Empty;

    public List<RouteGuardHandler> Guards { get; } = new();

    public Func<RouteContext, Component>? LoadingBuilder { get; set; }

    public RouteErrorComponentFactory? ErrorBuilder { get; set; }

    internal abstract RouteNode BuildNode();
}

/// <summary>页面路由可变构建器。</summary>
public sealed class PageRouteBuilder : RouteNodeBuilder
{
    internal PageRouteBuilder(string id, string path, RouteComponentFactory? syncFactory, AsyncRouteComponentFactory? asyncFactory)
        : base(id)
    {
        Path = path;
        SyncFactory = syncFactory;
        AsyncFactory = asyncFactory;
    }

    public string Path { get; set; }

    public RouteComponentFactory? SyncFactory { get; set; }

    public AsyncRouteComponentFactory? AsyncFactory { get; set; }

    public RouteRedirectHandler? RedirectHandler { get; set; }

    public bool PermanentRedirect { get; set; }

    public bool KeepAlive { get; set; }

    /// <summary>同路由参数变化时是否复用组件实例并触发 <c>OnRouteUpdate</c>（默认 true）。</summary>
    public bool ReuseOnParamChange { get; set; } = true;

    public PageRouteBuilder WithId(string id) { Id = id; return this; }

    public PageRouteBuilder WithName(string name) { Name = name; return this; }

    public PageRouteBuilder WithMeta(RouteMeta meta) { Meta = meta ?? RouteMeta.Empty; return this; }

    public PageRouteBuilder WithGuard(RouteGuardHandler guard) { Guards.Add(guard ?? throw new ArgumentNullException(nameof(guard))); return this; }

    public PageRouteBuilder WithGuard(RouteGuard guard)
    {
        if (guard is null) throw new ArgumentNullException(nameof(guard));
        Guards.Add(guard.CanActivateAsync);
        return this;
    }

    public PageRouteBuilder WithGuard(Func<RouteGuardContext, GuardResult> guard)
    {
        if (guard is null) throw new ArgumentNullException(nameof(guard));
        Guards.Add((ctx, _) => new ValueTask<GuardResult>(guard(ctx)));
        return this;
    }

    public PageRouteBuilder WithRedirect(string targetLocation, bool permanent = false)
    {
        RedirectHandler = (_, _) => new ValueTask<string?>(targetLocation);
        PermanentRedirect = permanent;
        return this;
    }

    public PageRouteBuilder WithRedirect(RouteRedirectHandler handler, bool permanent = false)
    {
        RedirectHandler = handler ?? throw new ArgumentNullException(nameof(handler));
        PermanentRedirect = permanent;
        return this;
    }

    public PageRouteBuilder WithLoading<TLoading>() where TLoading : Component, new()
    {
        LoadingBuilder = static _ => new TLoading();
        return this;
    }

    public PageRouteBuilder WithLoading(Func<RouteContext, Component> factory)
    {
        LoadingBuilder = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    public PageRouteBuilder WithError(RouteErrorComponentFactory factory)
    {
        ErrorBuilder = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    public PageRouteBuilder WithKeepAlive(bool keepAlive = true) { KeepAlive = keepAlive; return this; }

    public PageRouteBuilder WithReuseOnParamChange(bool reuse = true) { ReuseOnParamChange = reuse; return this; }

    internal override RouteNode BuildNode() => new PageRoute(
        Id,
        Path,
        Name,
        SyncFactory,
        AsyncFactory,
        Meta,
        Guards.Count == 0 ? Array.Empty<RouteGuardHandler>() : Guards.ToArray(),
        RedirectHandler,
        PermanentRedirect,
        KeepAlive,
        ReuseOnParamChange,
        LoadingBuilder,
        ErrorBuilder,
        BuildChildren());
}

/// <summary>嵌套布局壳可变构建器。</summary>
public sealed class ShellRouteBuilder : RouteNodeBuilder
{
    internal ShellRouteBuilder(string id, string? pathPrefix, RouteComponentFactory? syncFactory, AsyncRouteComponentFactory? asyncFactory)
        : base(id)
    {
        PathPrefix = pathPrefix;
        SyncFactory = syncFactory;
        AsyncFactory = asyncFactory;
    }

    public string? PathPrefix { get; set; }

    public RouteComponentFactory? SyncFactory { get; set; }

    public AsyncRouteComponentFactory? AsyncFactory { get; set; }

    public ShellRouteBuilder WithId(string id) { Id = id; return this; }

    public ShellRouteBuilder WithMeta(RouteMeta meta) { Meta = meta ?? RouteMeta.Empty; return this; }

    public ShellRouteBuilder WithGuard(RouteGuardHandler guard) { Guards.Add(guard ?? throw new ArgumentNullException(nameof(guard))); return this; }

    public ShellRouteBuilder WithGuard(RouteGuard guard)
    {
        if (guard is null) throw new ArgumentNullException(nameof(guard));
        Guards.Add(guard.CanActivateAsync);
        return this;
    }

    public ShellRouteBuilder WithGuard(Func<RouteGuardContext, GuardResult> guard)
    {
        if (guard is null) throw new ArgumentNullException(nameof(guard));
        Guards.Add((ctx, _) => new ValueTask<GuardResult>(guard(ctx)));
        return this;
    }

    public ShellRouteBuilder WithLoading<TLoading>() where TLoading : Component, new()
    {
        LoadingBuilder = static _ => new TLoading();
        return this;
    }

    public ShellRouteBuilder WithLoading(Func<RouteContext, Component> factory)
    {
        LoadingBuilder = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    public ShellRouteBuilder WithError(RouteErrorComponentFactory factory)
    {
        ErrorBuilder = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    internal override RouteNode BuildNode() => new ShellRoute(
        Id,
        PathPrefix,
        Name,
        SyncFactory,
        AsyncFactory,
        Meta,
        Guards.Count == 0 ? Array.Empty<RouteGuardHandler>() : Guards.ToArray(),
        LoadingBuilder,
        ErrorBuilder,
        BuildChildren());
}

/// <summary>多分支状态保持布局壳中的单个分支构建器。</summary>
public sealed class StatefulShellBranchBuilder : RouteContainerBuilder
{
    internal StatefulShellBranchBuilder(string id) => Id = id;

    public string Id { get; set; }

    public string? InitialLocation { get; set; }

    public RouteMeta Meta { get; set; } = RouteMeta.Empty;

    public StatefulShellBranchBuilder WithInitialLocation(string location) { InitialLocation = location; return this; }

    public StatefulShellBranchBuilder WithMeta(RouteMeta meta) { Meta = meta ?? RouteMeta.Empty; return this; }

    internal StatefulShellBranch BuildBranch() => new(Id, InitialLocation, Meta, BuildChildren());
}

/// <summary>多分支状态保持布局壳可变构建器。</summary>
public sealed class StatefulShellRouteBuilder : RouteNodeBuilder
{
    internal StatefulShellRouteBuilder(string id, string? pathPrefix, RouteComponentFactory factory)
        : base(id)
    {
        PathPrefix = pathPrefix;
        Factory = factory;
    }

    public string? PathPrefix { get; set; }

    public RouteComponentFactory Factory { get; set; }

    public List<StatefulShellBranchBuilder> Branches { get; } = new();

    public StatefulShellBranchBuilder Branch(Action<StatefulShellBranchBuilder> configure, string? id = null, string? initialLocation = null, RouteMeta? meta = null)
    {
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        var branch = new StatefulShellBranchBuilder(id ?? NextAutoId("branch"))
        {
            InitialLocation = initialLocation,
            Meta = meta ?? RouteMeta.Empty,
        };
        configure(branch);
        Branches.Add(branch);
        return branch;
    }

    public StatefulShellRouteBuilder WithGuard(RouteGuardHandler guard) { Guards.Add(guard ?? throw new ArgumentNullException(nameof(guard))); return this; }

    public StatefulShellRouteBuilder WithGuard(RouteGuard guard)
    {
        if (guard is null) throw new ArgumentNullException(nameof(guard));
        Guards.Add(guard.CanActivateAsync);
        return this;
    }

    internal override RouteNode BuildNode()
    {
        var branches = new StatefulShellBranch[Branches.Count];
        for (int i = 0; i < Branches.Count; i++)
            branches[i] = Branches[i].BuildBranch();
        return new StatefulShellRoute(
            Id,
            PathPrefix,
            Name,
            Factory,
            Meta,
            Guards.Count == 0 ? Array.Empty<RouteGuardHandler>() : Guards.ToArray(),
            LoadingBuilder,
            ErrorBuilder,
            branches);
    }
}

/// <summary>重定向节点构建器。</summary>
public sealed class RedirectRouteBuilder : RouteNodeBuilder
{
    internal RedirectRouteBuilder(string id, string fromPath, RouteRedirectHandler resolver, bool permanent)
        : base(id)
    {
        FromPath = fromPath;
        Resolver = resolver;
        Permanent = permanent;
    }

    public string FromPath { get; set; }

    public RouteRedirectHandler Resolver { get; set; }

    public bool Permanent { get; set; }

    internal override RouteNode BuildNode() => new RedirectRoute(
        Id,
        FromPath,
        Name,
        Resolver,
        Permanent,
        Meta,
        Guards.Count == 0 ? Array.Empty<RouteGuardHandler>() : Guards.ToArray());
}

/// <summary>404 兜底节点构建器。</summary>
public sealed class FallbackRouteBuilder : RouteNodeBuilder
{
    internal FallbackRouteBuilder(string id, RouteComponentFactory? syncFactory, AsyncRouteComponentFactory? asyncFactory)
        : base(id)
    {
        SyncFactory = syncFactory;
        AsyncFactory = asyncFactory;
    }

    public RouteComponentFactory? SyncFactory { get; set; }

    public AsyncRouteComponentFactory? AsyncFactory { get; set; }

    internal override RouteNode BuildNode() => new FallbackRoute(Id, Name, SyncFactory, AsyncFactory, Meta);
}

/// <summary>
/// 顶层路由器配置构建器。既可直接手写配置式路由，也可由文件式路由生成器产出（<c>AppRoutes.CreateBuilder()</c>）后再做二次修改。
/// </summary>
public sealed class RouterBuilder : RouteContainerBuilder
{
    /// <summary>初始位置（默认 <c>"/"</c>）。</summary>
    public string InitialLocation { get; set; } = "/";

    /// <summary>路径匹配是否区分大小写（默认 false）。</summary>
    public bool CaseSensitive { get; set; }

    /// <summary>单次导航允许的最大重定向跳转次数（防止死循环，默认 8）。</summary>
    public int MaxRedirects { get; set; } = 8;

    /// <summary>解析自定义协议 DeepLink 时忽略的 host 名（例如 <c>myapp://open/users/1</c> 中忽略 <c>"open"</c>）。</summary>
    public List<string> DeepLinkIgnoredHosts { get; } = new();

    /// <summary>全局进入守卫（按注册顺序执行）。</summary>
    public List<RouteGuardHandler> GlobalGuards { get; } = new();

    /// <summary>全局默认异步加载占位组件工厂。</summary>
    public Func<RouteContext, Component>? DefaultLoadingBuilder { get; set; }

    /// <summary>全局默认错误回退组件工厂。</summary>
    public RouteErrorComponentFactory? DefaultErrorBuilder { get; set; }

    /// <summary>添加异步全局进入守卫。</summary>
    public RouterBuilder GlobalGuard(RouteGuardHandler guard)
    {
        GlobalGuards.Add(guard ?? throw new ArgumentNullException(nameof(guard)));
        return this;
    }

    /// <summary>添加具名全局进入守卫。</summary>
    public RouterBuilder GlobalGuard(RouteGuard guard)
    {
        if (guard is null) throw new ArgumentNullException(nameof(guard));
        GlobalGuards.Add(guard.CanActivateAsync);
        return this;
    }

    /// <summary>添加同步全局进入守卫。</summary>
    public RouterBuilder GlobalGuard(Func<RouteGuardContext, GuardResult> guard)
    {
        if (guard is null) throw new ArgumentNullException(nameof(guard));
        GlobalGuards.Add((ctx, _) => new ValueTask<GuardResult>(guard(ctx)));
        return this;
    }

    /// <summary>设置全局默认异步懒加载占位组件。</summary>
    public RouterBuilder Loading<TLoading>() where TLoading : Component, new()
    {
        DefaultLoadingBuilder = static _ => new TLoading();
        return this;
    }

    /// <summary>设置全局默认异步懒加载占位组件工厂。</summary>
    public RouterBuilder Loading(Func<RouteContext, Component> factory)
    {
        DefaultLoadingBuilder = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <summary>设置全局默认错误回退组件工厂。</summary>
    public RouterBuilder Error(RouteErrorComponentFactory factory)
    {
        DefaultErrorBuilder = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <summary>冻结路由树并创建 <see cref="Router"/> 实例。</summary>
    public Router Build(RouterHistory? history = null)
    {
        if (MaxRedirects < 1) throw new ArgumentOutOfRangeException(nameof(MaxRedirects), "MaxRedirects must be at least 1.");
        var config = new RouterConfig(
            BuildChildren(),
            InitialLocation,
            CaseSensitive,
            MaxRedirects,
            GlobalGuards.ToArray(),
            DeepLinkIgnoredHosts.ToArray(),
            DefaultLoadingBuilder,
            DefaultErrorBuilder);
        return new Router(config, history);
    }
}

/// <summary>冻结后的路由器配置快照。</summary>
public sealed class RouterConfig
{
    internal RouterConfig(
        IReadOnlyList<RouteNode> routes,
        string initialLocation,
        bool caseSensitive,
        int maxRedirects,
        IReadOnlyList<RouteGuardHandler> globalGuards,
        IReadOnlyList<string> deepLinkIgnoredHosts,
        Func<RouteContext, Component>? defaultLoadingBuilder,
        RouteErrorComponentFactory? defaultErrorBuilder)
    {
        Routes = routes;
        InitialLocation = RouteLocation.Parse(initialLocation).FullPath;
        CaseSensitive = caseSensitive;
        MaxRedirects = maxRedirects;
        GlobalGuards = globalGuards;
        DeepLinkIgnoredHosts = deepLinkIgnoredHosts;
        DefaultLoadingBuilder = defaultLoadingBuilder;
        DefaultErrorBuilder = defaultErrorBuilder;
    }

    public IReadOnlyList<RouteNode> Routes { get; }

    public string InitialLocation { get; }

    public bool CaseSensitive { get; }

    public int MaxRedirects { get; }

    public IReadOnlyList<RouteGuardHandler> GlobalGuards { get; }

    public IReadOnlyList<string> DeepLinkIgnoredHosts { get; }

    public Func<RouteContext, Component>? DefaultLoadingBuilder { get; }

    public RouteErrorComponentFactory? DefaultErrorBuilder { get; }
}
