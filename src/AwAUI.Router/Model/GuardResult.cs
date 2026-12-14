using System;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Router;

/// <summary>
/// 路由守卫的执行结果封闭层次（C# 15 <c>closed</c> 类）：放行、重定向、取消或报错。
/// </summary>
public closed class GuardResult
{
    /// <summary>放行单例。</summary>
    public static AllowGuardResult AllowResult { get; } = new();

    /// <summary>取消单例。</summary>
    public static CancelGuardResult CancelResult { get; } = new();

    /// <summary>放行本次导航。</summary>
    public static GuardResult Allow() => AllowResult;

    /// <summary>取消本次导航，保持当前页面不动。</summary>
    public static GuardResult Cancel() => CancelResult;

    /// <summary>重定向到新位置。</summary>
    public static GuardResult Redirect(string targetLocation, bool permanent = false) =>
        new RedirectGuardResult(targetLocation, permanent);

    /// <summary>中止导航并进入错误展示。</summary>
    public static GuardResult Error(Exception exception) =>
        new ErrorGuardResult(exception);
}

/// <summary>允许继续导航。</summary>
public sealed class AllowGuardResult : GuardResult
{
    internal AllowGuardResult() { }
}

/// <summary>取消本次导航。</summary>
public sealed class CancelGuardResult : GuardResult
{
    internal CancelGuardResult() { }
}

/// <summary>将导航重定向到指定目标位置。</summary>
public sealed class RedirectGuardResult : GuardResult
{
    internal RedirectGuardResult(string targetLocation, bool permanent)
    {
        if (string.IsNullOrWhiteSpace(targetLocation))
            throw new ArgumentException("Redirect target location cannot be null or empty.", nameof(targetLocation));
        TargetLocation = targetLocation;
        Permanent = permanent;
    }

    /// <summary>重定向目标 URL。</summary>
    public string TargetLocation { get; }

    /// <summary>是否为永久重定向。</summary>
    public bool Permanent { get; }
}

/// <summary>导航因异常或拒绝错误而中止。</summary>
public sealed class ErrorGuardResult : GuardResult
{
    internal ErrorGuardResult(Exception exception) =>
        Exception = exception ?? throw new ArgumentNullException(nameof(exception));

    public Exception Exception { get; }
}

/// <summary>异步路由进入守卫委托。</summary>
public delegate ValueTask<GuardResult> RouteGuardHandler(RouteGuardContext context, CancellationToken cancellationToken);

/// <summary>同步/异步重定向解析委托；返回 null 表示不重定向。</summary>
public delegate ValueTask<string?> RouteRedirectHandler(RouteGuardContext context, CancellationToken cancellationToken);

/// <summary>
/// 可复用的具名路由守卫抽象基类（符合 AwAUI 优先抽象类的设计规则）。
/// </summary>
public abstract class RouteGuard
{
    /// <summary>进入目标路由前执行校验，返回放行、重定向、取消或错误。</summary>
    public abstract ValueTask<GuardResult> CanActivateAsync(RouteGuardContext context, CancellationToken cancellationToken);
}

/// <summary>守卫执行时的上下文信息。</summary>
public sealed class RouteGuardContext
{
    internal RouteGuardContext(
        Router router,
        RouteSnapshot? from,
        RouteMatch to,
        RouterNavigationKind kind,
        object? extra)
    {
        Router = router;
        From = from;
        To = to;
        Kind = kind;
        Extra = extra;
    }

    /// <summary>所属路由器。</summary>
    public Router Router { get; }

    /// <summary>离开前的路由快照；首次导航时为 null。</summary>
    public RouteSnapshot? From { get; }

    /// <summary>即将进入的匹配结果（含参数、查询、合并元数据与匹配链）。</summary>
    public RouteMatch To { get; }

    /// <summary>导航种类。</summary>
    public RouterNavigationKind Kind { get; }

    /// <summary>调用方附加的内存态扩展对象（不写入 URL）。</summary>
    public object? Extra { get; }

    /// <summary>快捷访问目标完整路径。</summary>
    public string FullPath => To.Location.FullPath;

    /// <summary>快捷访问目标路径参数。</summary>
    public RouteParams Params => To.Params;

    /// <summary>快捷访问目标查询参数。</summary>
    public QueryParams Query => To.Location.Query;

    /// <summary>快捷访问目标合并元数据。</summary>
    public RouteMeta Meta => To.Meta;
}

/// <summary>离开当前页面时的守卫上下文。</summary>
public sealed class RouteLeaveContext
{
    internal RouteLeaveContext(
        Router router,
        RouteSnapshot from,
        RouteLocation? targetLocation,
        RouterNavigationKind kind)
    {
        Router = router;
        From = from;
        TargetLocation = targetLocation;
        Kind = kind;
    }

    public Router Router { get; }

    public RouteSnapshot From { get; }

    public RouteLocation? TargetLocation { get; }

    public RouterNavigationKind Kind { get; }
}
