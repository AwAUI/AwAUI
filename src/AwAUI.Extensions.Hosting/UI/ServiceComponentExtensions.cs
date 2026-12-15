using System;
using System.Diagnostics.CodeAnalysis;
using AwAUI.Extensions.DependencyInjection;
using AwAUI.UI;

namespace AwAUI.Extensions.Hosting;

/// <summary>
/// 任意 <see cref="Component"/>（包括默认继承 <see cref="Component"/> 的 <c>.awaui</c> 组件）解析服务的扩展方法（design/59 §3，D99）。
/// 容器按 <see cref="ServiceProviderContext"/> 的顺序查找；在 <c>Build()</c> 中调用时，祖先边界替换容器会让本组件重建。
/// <example>
/// <code>
/// protected override Node Build()
/// {
///     var todos = this.UseService&lt;TodoRepository&gt;();
///     ...
/// }
/// </code>
/// </example>
/// </summary>
public static class ServiceComponentExtensions
{
    /// <summary>读取组件可用的容器；找不到时抛出 <see cref="InvalidOperationException"/>。</summary>
    public static IServiceProvider UseServiceProvider(this Component component) => ServiceProviderContext.Get(component);

    /// <summary>尝试读取组件可用的容器。</summary>
    public static bool TryUseServiceProvider(this Component component, out IServiceProvider services) =>
        ServiceProviderContext.TryGet(component, out services);

    /// <summary>解析服务 <typeparamref name="T"/>；没有容器或未注册时抛出 <see cref="InvalidOperationException"/>。</summary>
    public static T UseService<T>(this Component component) where T : class
    {
        var services = ServiceProviderContext.Get(component);
        return services.GetService(typeof(T)) switch
        {
            T service => service,
            null => throw new InvalidOperationException(
                "No service for type '" + typeof(T).FullName + "' is registered in the IServiceProvider available to component '" + component.GetType().Name + "'."),
            var other => throw new InvalidOperationException(
                "The service registered for '" + typeof(T).FullName + "' has incompatible type '" + other.GetType().FullName + "'."),
        };
    }

    /// <summary>尝试解析服务 <typeparamref name="T"/>；没有容器或未注册时返回 false。</summary>
    public static bool TryUseService<T>(this Component component, [NotNullWhen(true)] out T? service) where T : class
    {
        if (ServiceProviderContext.TryGet(component, out var services) && services.GetService(typeof(T)) is T resolved)
        {
            service = resolved;
            return true;
        }
        service = null;
        return false;
    }

    /// <summary>按注册顺序解析 <typeparamref name="T"/> 的全部实现；没有容器时抛出异常，没有实现时返回空数组。</summary>
    public static T[] UseServices<T>(this Component component) where T : class =>
        AwAuiServiceProviderExtensions.GetServices<T>(ServiceProviderContext.Get(component));
}

/// <summary><see cref="Application"/> 代码访问应用级容器的扩展方法（容器由桌面集成或 <see cref="ServiceProviderContext.Attach(Application, IServiceProvider)"/> 附加）。</summary>
public static class ApplicationServiceExtensions
{
    /// <summary>读取应用级容器；未附加时抛出 <see cref="InvalidOperationException"/>。</summary>
    public static IServiceProvider GetServiceProvider(this Application application)
    {
        if (ServiceProviderContext.TryGet(application, out var services)) return services;
        throw new InvalidOperationException(
            "No IServiceProvider is attached to the application. Use AwAppBuilder.UseServiceProvider(...) / UseHosting(...) with RunHosted<TApp>(), " +
            "or call ServiceProviderContext.Attach(application, services).");
    }

    /// <summary>尝试读取应用级容器。</summary>
    public static bool TryGetServiceProvider(this Application application, out IServiceProvider services) =>
        ServiceProviderContext.TryGet(application, out services);

    /// <summary>从应用级容器解析 <typeparamref name="T"/>；未注册时返回 null。</summary>
    public static T? GetService<T>(this Application application) where T : class =>
        ServiceProviderContext.TryGet(application, out var services) ? services.GetService(typeof(T)) as T : null;

    /// <summary>从应用级容器解析 <typeparamref name="T"/>；没有容器或未注册时抛出 <see cref="InvalidOperationException"/>。</summary>
    public static T GetRequiredService<T>(this Application application) where T : class =>
        application.GetServiceProvider().GetService(typeof(T)) as T
        ?? throw new InvalidOperationException("No service for type '" + typeof(T).FullName + "' has been registered in the application's IServiceProvider.");
}
