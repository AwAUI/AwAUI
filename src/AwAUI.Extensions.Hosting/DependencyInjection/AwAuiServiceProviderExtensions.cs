using System;
using System.Collections.Generic;

namespace AwAUI.Extensions.DependencyInjection;

/// <summary>
/// 任意 <see cref="IServiceProvider"/> 上的泛型解析便捷方法（零反射，适用于内置容器与外部容器）。
/// <para>
/// 放在 <c>AwAUI.Extensions.DependencyInjection</c> 命名空间：同时使用 <c>Microsoft.Extensions.DependencyInjection</c> 的应用
/// 不导入本命名空间即可避免同名扩展方法的二义性。
/// </para>
/// </summary>
public static class AwAuiServiceProviderExtensions
{
    /// <summary>解析 <typeparamref name="T"/>；未注册时返回 null。</summary>
    public static T? GetService<T>(this IServiceProvider provider) where T : class
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        return provider.GetService(typeof(T)) as T;
    }

    /// <summary>解析 <typeparamref name="T"/>；未注册时抛出 <see cref="InvalidOperationException"/>。</summary>
    public static T GetRequiredService<T>(this IServiceProvider provider) where T : class
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        return provider.GetService(typeof(T)) switch
        {
            T service => service,
            null => throw new InvalidOperationException("No service for type '" + typeof(T).FullName + "' has been registered."),
            var other => throw new InvalidOperationException(
                "The service registered for '" + typeof(T).FullName + "' has incompatible type '" + other.GetType().FullName + "'."),
        };
    }

    /// <summary>按注册顺序解析 <typeparamref name="T"/> 的全部实现；一个都没有时返回空数组。</summary>
    public static T[] GetServices<T>(this IServiceProvider provider) where T : class
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        switch (provider.GetService(typeof(IEnumerable<T>)))
        {
            case T[] array:
                return array;
            case IEnumerable<T> sequence:
                var list = new List<T>();
                foreach (var item in sequence) list.Add(item);
                return list.ToArray();
            default:
                return Array.Empty<T>();
        }
    }
}
