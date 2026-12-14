using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.UI;

namespace AwAUI.Router;

/// <summary>路由器导航操作种类。</summary>
public enum RouterNavigationKind : byte
{
    /// <summary>初始化首次路由解析。</summary>
    Initial,

    /// <summary>声明式 URL 跳转（对齐路由树与外壳分支，并写入历史）。</summary>
    Go,

    /// <summary>栈式压入页面（可等待被压入页面 <c>Pop(result)</c> 回传结果）。</summary>
    Push,

    /// <summary>替换当前栈顶页面。</summary>
    Replace,

    /// <summary>页面显式弹出自身。</summary>
    Pop,

    /// <summary>后退导航（含平台返回键）。</summary>
    Back,

    /// <summary>弹出直至命中指定目标路由。</summary>
    PopTo,

    /// <summary>弹出到栈底根页面。</summary>
    PopToRoot,

    /// <summary>由重定向规则或守卫触发的重定向。</summary>
    Redirect,

    /// <summary>由 DeepLink URI 触发的跳转。</summary>
    DeepLink,

    /// <summary>外部历史适配器（如浏览器前进/后退）触发的同步。</summary>
    ExternalHistory,
}

/// <summary>导航结果状态。</summary>
public enum RouteNavigationStatus : byte
{
    Succeeded,
    Cancelled,
    NotFound,
    Error,
}

/// <summary>单次导航操作的结果报告。</summary>
public sealed class RouteNavigationResult
{
    internal RouteNavigationResult(
        RouteNavigationStatus status,
        RouteLocation location,
        int redirectCount = 0,
        Exception? exception = null)
    {
        Status = status;
        Location = location;
        RedirectCount = redirectCount;
        Exception = exception;
    }

    public RouteNavigationStatus Status { get; }

    public bool Succeeded => Status == RouteNavigationStatus.Succeeded;

    public bool WasCancelled => Status == RouteNavigationStatus.Cancelled;

    public RouteLocation Location { get; }

    public int RedirectCount { get; }

    public Exception? Exception { get; }
}

/// <summary>路由配置或运行时异常。</summary>
public class RouterException : InvalidOperationException
{
    public RouterException(string message) : base(message) { }

    public RouterException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>一次路径匹配产生的不可变匹配结果。</summary>
public sealed class RouteMatch
{
    internal RouteMatch(
        RouteLocation location,
        CompiledRoute compiled,
        RouteParams parameters)
    {
        Location = location;
        Compiled = compiled;
        Params = parameters;
    }

    internal CompiledRoute Compiled { get; }

    /// <summary>规范化后的完整位置。</summary>
    public RouteLocation Location { get; }

    /// <summary>提取到的路径参数。</summary>
    public RouteParams Params { get; }

    /// <summary>查询参数。</summary>
    public QueryParams Query => Location.Query;

    /// <summary>沿布局壳到目标页面合并后的元数据。</summary>
    public RouteMeta Meta => Compiled.MergedMeta;

    /// <summary>目标叶子节点的路由名（若有）。</summary>
    public string? RouteName => Compiled.Leaf.Name;

    /// <summary>目标叶子节点的路由 ID。</summary>
    public string RouteId => Compiled.Leaf.Id;

    /// <summary>命中的规范化路径模板。</summary>
    public string Template => Compiled.Pattern.Template;

    /// <summary>是否为 404 兜底路由匹配。</summary>
    public bool IsFallback => Compiled.IsFallback;

    /// <summary>从外层布局到目标叶子的完整路由节点链。</summary>
    public IReadOnlyList<RouteNode> MatchedChain => Compiled.Chain;
}

/// <summary>传给页面/布局工厂与组件生命周期钩子的路由上下文。</summary>
public sealed class RouteContext
{
    internal RouteContext(Router router, RouteMatch match, object? extra = null)
    {
        Router = router;
        Match = match;
        Extra = extra;
    }

    public Router Router { get; }

    public RouteMatch Match { get; }

    public RouteLocation Location => Match.Location;

    public RouteParams Params => Match.Params;

    public QueryParams Query => Match.Query;

    public RouteMeta Meta => Match.Meta;

    /// <summary>导航时传入的内存态附加对象（不编码进 URL）。</summary>
    public object? Extra { get; }
}

/// <summary>错误回退组件接收的上下文。</summary>
public sealed class RouteErrorContext
{
    internal RouteErrorContext(Router router, RouteLocation location, Exception exception, RouteMatch? match)
    {
        Router = router;
        Location = location;
        Exception = exception;
        Match = match;
    }

    public Router Router { get; }

    public RouteLocation Location { get; }

    public Exception Exception { get; }

    public RouteMatch? Match { get; }
}

/// <summary>导航栈中的单个条目。</summary>
public sealed class RouteStackEntry
{
    internal RouteStackEntry(
        long key,
        RouteMatch match,
        object? extra,
        bool isLoading = false,
        Exception? error = null,
        TaskCompletionSource<object?>? resultCompletion = null)
    {
        Key = key;
        Match = match;
        Extra = extra;
        IsLoading = isLoading;
        Error = error;
        ResultCompletion = resultCompletion ?? new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>协调器复用与实例身份标识。</summary>
    public long Key { get; }

    /// <summary>当前条目的路由匹配结果（同路由参数变更复用时可能原地更新）。</summary>
    public RouteMatch Match { get; internal set; }

    /// <summary>附加内存对象。</summary>
    public object? Extra { get; internal set; }

    /// <summary>页面实例缓存（按节点链索引存放：布局壳实例与叶子页面实例）。</summary>
    internal Component? LeafInstance { get; set; }

    /// <summary>异步页面是否仍在加载中。</summary>
    public bool IsLoading { get; internal set; }

    /// <summary>异步加载或守卫阶段捕获的错误。</summary>
    public Exception? Error { get; internal set; }

    /// <summary>条目的生命周期状态。</summary>
    public NavigationLifecycleState LifecycleState { get; internal set; } = NavigationLifecycleState.Created;

    /// <summary>内存态页面级状态袋。</summary>
    public IDictionary<string, object?> StateBag { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);

    internal TaskCompletionSource<object?> ResultCompletion { get; }

    /// <summary>快捷访问条目完整路径。</summary>
    public string FullPath => Match.Location.FullPath;

    /// <summary>快捷访问条目路由名。</summary>
    public string? RouteName => Match.RouteName;
}

/// <summary>
/// 路由器的响应式状态快照（承载在 <see cref="State{T}"/> 中）。
/// 任何组件在 <c>Build()</c> 中读取 <see cref="Router.Current"/> 或调用 <c>this.UseRoute()</c> 都会自动建立响应式订阅。
/// </summary>
public sealed class RouteSnapshot
{
    internal RouteSnapshot(
        long version,
        RouteLocation location,
        RouteMatch? match,
        IReadOnlyList<RouteStackEntry> stack,
        bool isNavigating,
        bool isLoading,
        Exception? error,
        IReadOnlyDictionary<string, int> activeShellBranches)
    {
        Version = version;
        Location = location;
        Match = match;
        Stack = stack;
        IsNavigating = isNavigating;
        IsLoading = isLoading;
        Error = error;
        ActiveShellBranches = activeShellBranches;
    }

    internal long Version { get; }

    /// <summary>当前规范化位置。</summary>
    public RouteLocation Location { get; }

    /// <summary>当前匹配结果；初始尚未解析或无兜底 404 时为 null。</summary>
    public RouteMatch? Match { get; }

    /// <summary>当前导航栈的不可变快照（栈底在前，栈顶在后）。</summary>
    public IReadOnlyList<RouteStackEntry> Stack { get; }

    /// <summary>当前栈顶活跃条目。</summary>
    public RouteStackEntry? CurrentEntry => Stack.Count > 0 ? Stack[Stack.Count - 1] : null;

    /// <summary>是否可以弹出上一页。</summary>
    public bool CanPop => Stack.Count > 1;

    /// <summary>是否有异步导航或守卫正在执行。</summary>
    public bool IsNavigating { get; }

    /// <summary>当前页面是否处于异步懒加载中。</summary>
    public bool IsLoading { get; }

    /// <summary>最近一次路由加载/守卫错误（若存在）。</summary>
    public Exception? Error { get; }

    /// <summary>每个 <see cref="StatefulShellRoute.Id"/> 当前激活的分支索引。</summary>
    public IReadOnlyDictionary<string, int> ActiveShellBranches { get; }

    /// <summary>当前完整路径。</summary>
    public string FullPath => Location.FullPath;

    /// <summary>当前路径部分（不含查询与片段）。</summary>
    public string Path => Location.Path;

    /// <summary>当前路径参数。</summary>
    public RouteParams Params => Match?.Params ?? RouteParams.Empty;

    /// <summary>当前查询参数。</summary>
    public QueryParams Query => Location.Query;

    /// <summary>当前合并元数据。</summary>
    public RouteMeta Meta => Match?.Meta ?? RouteMeta.Empty;

    /// <summary>当前路由名称。</summary>
    public string? RouteName => Match?.RouteName;
}
