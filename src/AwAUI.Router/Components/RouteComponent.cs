using System;
using System.Threading.Tasks;
using AwAUI.UI;

namespace AwAUI.Router;

/// <summary>
/// 路由页面可选基类：为需要强类型路由生命周期钩子的页面组件提供便捷虚方法。
/// 普通 <see cref="Component"/> 或 <c>.awaui</c> 组件无需继承本类，也可直接通过扩展方法
/// <see cref="RouterComponentExtensions.UseRouter(Component)"/> 与 <see cref="RouterComponentExtensions.UseRoute(Component)"/> 接入路由。
/// </summary>
public abstract partial class RouteComponent : Component
{
    /// <summary>快捷读取当前路由器。</summary>
    protected Router Router => this.UseRouter();

    /// <summary>快捷读取当前响应式路由快照。</summary>
    protected RouteSnapshot Route => this.UseRoute();

    /// <summary>页面首次进入路由前景时调用。</summary>
    protected virtual void OnRouteEnter(RouteContext context) { }

    /// <summary>同一路由实例被复用且路径参数或查询参数发生变化时调用（例如 <c>/users/1</c> → <c>/users/2</c>）。</summary>
    protected virtual void OnRouteUpdate(RouteContext context) { }

    /// <summary>页面离开前景时调用（被新页面覆盖进入后台，或被弹出/替换销毁）。</summary>
    protected virtual void OnRouteLeave(RouteLeaveContext context) { }

    /// <summary>上方栈页弹出后，本页面重新回到前景时调用。</summary>
    protected virtual void OnRouteReturn(RouteContext context, object? result) { }

    /// <summary>离开守卫：返回 false 可阻止本次离开（如未保存表单确认）。默认允许离开。</summary>
    protected virtual ValueTask<bool> CanLeaveRouteAsync(RouteLeaveContext context) => new(true);

    internal void InvokeOnRouteEnter(RouteContext context) => OnRouteEnter(context);

    internal void InvokeOnRouteUpdate(RouteContext context) => OnRouteUpdate(context);

    internal void InvokeOnRouteLeave(RouteLeaveContext context) => OnRouteLeave(context);

    internal void InvokeOnRouteReturn(RouteContext context, object? result) => OnRouteReturn(context, result);

    internal ValueTask<bool> InvokeCanLeaveRouteAsync(RouteLeaveContext context) => CanLeaveRouteAsync(context);
}

/// <summary>
/// 任意 <see cref="Component"/>（包含默认继承 <see cref="Component"/> 的 <c>.awaui</c> 组件）使用的路由上下文与响应式 Hook 扩展方法。
/// </summary>
public static class RouterComponentExtensions
{
    /// <summary>读取最近祖先 <see cref="RouterView"/> 提供的 <see cref="Router"/> 实例。</summary>
    public static Router UseRouter(this Component component)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        if (component.TryGetContext<Router>(out var router)) return router;
        throw new InvalidOperationException("No ancestor RouterView provides a Router context.");
    }

    /// <summary>尝试读取最近祖先 <see cref="RouterView"/> 提供的 <see cref="Router"/> 实例。</summary>
    public static bool TryUseRouter(this Component component, out Router router)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        return component.TryGetContext(out router);
    }

    /// <summary>读取当前响应式路由快照；在 <c>Build()</c> 中调用会自动订阅路由变化。</summary>
    public static RouteSnapshot UseRoute(this Component component) => component.UseRouter().Current;

    /// <summary>读取当前响应式路径参数。</summary>
    public static RouteParams UseRouteParams(this Component component) => component.UseRoute().Params;

    /// <summary>读取当前响应式查询参数。</summary>
    public static QueryParams UseQueryParams(this Component component) => component.UseRoute().Query;

    /// <summary>读取当前响应式合并元数据。</summary>
    public static RouteMeta UseRouteMeta(this Component component) => component.UseRoute().Meta;

    /// <summary>为组件注册离开守卫（返回注销句柄，组件卸载或条目销毁时自动清理）。</summary>
    public static IDisposable UseRouteLeaveGuard(this Component component, RouteLeaveGuardHandler guard) =>
        component.UseRouter().RegisterLeaveGuard(component, guard);
}
