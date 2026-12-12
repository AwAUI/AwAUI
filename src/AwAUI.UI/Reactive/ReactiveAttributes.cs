using System;

namespace AwAUI.UI;

/// <summary>
/// 声明组件或 Store 的响应式状态（design/39 D86）：
/// 同时支持 C# 13/14 <c>partial</c> 属性（<c>[State] private partial int Count { get; set; }</c>）与传统字段
/// （<c>[State] private int _count;</c>）。
/// <para>
/// 组件 Props 载体仅存储原生值字段（0 堆分配），依赖追踪槽位惰性分配于存活实例的 <c>Component._live</c> 上；
/// 且带本特性的成员即使为 <c>public</c> 也不会被 <c>ComponentGlueGenerator</c> 视为 Props。
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
public sealed class StateAttribute : Attribute
{
    public StateAttribute() { }

    /// <summary>用于 <c>partial</c> 属性的编译期常量初值。</summary>
    public StateAttribute(object? initialValue) => InitialValue = initialValue;

    /// <summary>用于 <c>partial</c> 属性的编译期常量初值。</summary>
    public object? InitialValue { get; set; }

    /// <summary>非编译期常量初值的工厂方法名（如 <c>nameof(CreateItems)</c>），首次读取或写入前惰性初始化。</summary>
    public string? Factory { get; set; }

    /// <summary>自定义 <see cref="System.Collections.Generic.IEqualityComparer{T}"/> 静态成员名（默认使用 <c>EqualityComparer&lt;T&gt;.Default</c>）。</summary>
    public string? Comparer { get; set; }
}

/// <summary>
/// 声明 60–120Hz 高频视觉状态（design/39 D85/D86）：
/// 写入时走极轻直连通道标脏关联的 <see cref="Graphics.VisualSlotTable"/>，绝不触发组件 <c>Build()</c>、CSS 级联与布局；
/// 源生成器同时产出零分配伴生值类型控制器（如 <c>OffsetXMotion</c>），通过帧管线内置 VSync <c>MotionEngine</c> 驱动弹簧/衰减/缓动动画。
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
public sealed class MotionAttribute : Attribute
{
    public MotionAttribute() { }

    public MotionAttribute(float initialValue) => InitialValue = initialValue;

    public float InitialValue { get; set; }
}

/// <summary>
/// 声明惰性缓存的派生计算属性（design/39 D86）：
/// 纯 C# 中标在无参方法上（如 <c>[Computed] private int ComputeTotal() =&gt; Items.Count;</c>）自动生成同名缓存属性 <c>Total</c>；
/// 在 <c>.awaui</c> 文件的 <c>@code</c> 中也可直接标在只读属性上。
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
public sealed class ComputedAttribute : Attribute
{
    /// <summary>可选显式指定生成的属性名（默认自动去除 <c>Get</c> / <c>Compute</c> 前缀）。</summary>
    public string? Name { get; set; }
}
