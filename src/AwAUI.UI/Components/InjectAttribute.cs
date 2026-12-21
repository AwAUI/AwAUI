using System;
using System.Threading;

namespace AwAUI.UI;

/// <summary>
/// 声明组件上的依赖注入只读 <c>partial</c> 属性（Issue #54）：由源生成器（<c>AwAUI.Generators</c>）在编译期生成
/// 零反射、零 Props 载体字段、O(1) 缓存的服务解析访问器。
/// <para>
/// 仅支持 <c>Component</c> 子类上的实例只读 <c>partial</c> 属性，例如：
/// <code>
/// [Inject] protected partial ILogger Logger { get; }
/// [Inject] protected partial IAnalytics? Analytics { get; }
/// </code>
/// 非可空类型按必需服务解析（未注册时抛出 <see cref="InvalidOperationException"/>），可空类型按可选服务解析（未注册时返回 <c>null</c>）。
/// 容器查找顺序：最近祖先 <c>ServiceProviderBoundary</c> / <c>ServiceScopeBoundary</c> → <see cref="UIHost"/> → <see cref="Application.Current"/>；
/// 未命中时自动回落到祖先 <see cref="Context.Provide{T}"/>。
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
public sealed class InjectAttribute : Attribute
{
}

/// <summary>
/// 组件树中的 <see cref="IServiceProvider"/> 边界内部契约（由 <c>AwAUI.Extensions.Hosting</c> 的
/// <c>ServiceProviderBoundary</c> / <c>ServiceScopeBoundary</c> 实现），使 <c>AwAUI.UI</c> 无需反向引用宿主扩展包即可实现零分配快路径解析。
/// </summary>
internal interface IServiceProviderBoundary
{
    /// <summary>当前提供的容器（不触发响应式依赖读取，由运行时通过 <see cref="BoundaryCell"/> 统一管理订阅）。</summary>
    IServiceProvider? CurrentServices { get; }

    /// <summary>容器替换时触发后代重建的响应式单元；不可替换的边界（如作用域边界）返回 <c>null</c>。</summary>
    ReactiveCell? BoundaryCell { get; }
}

/// <summary>内部标记接口，供协调器 O(1) 维护 <see cref="UIRoot._contextProviderCount"/>。</summary>
internal interface IContextProviderMarker
{
}

/// <summary>
/// 全局容器与上下文代次注册表：任一 <see cref="UIHost"/> / <see cref="Application"/> 容器附加/移除、边界容器切换或上下文值变更时递增，
/// 让所有组件的 <c>@inject</c> / <c>[Inject]</c> 热路径只需一次整数比较即可 O(1) 命中缓存。
/// </summary>
internal static class ServiceProviderRegistry
{
    // 起始值 1，确保新分配的 ComponentObserver（InjectedGen 默认为 0）首次访问必然未命中缓存。
    static int s_generation = 1;

    /// <summary>当前容器拓扑代次（永不为 0）。</summary>
    internal static int Generation => Volatile.Read(ref s_generation);

    /// <summary>递增代次以失效所有组件的服务解析缓存。</summary>
    internal static void BumpGeneration()
    {
        if (Interlocked.Increment(ref s_generation) == 0)
            Interlocked.Increment(ref s_generation);
    }
}
