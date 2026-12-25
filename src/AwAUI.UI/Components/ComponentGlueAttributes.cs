using System;

namespace AwAUI.UI;

/// <summary>
/// 标记在 <see cref="Component"/> 子类上：指示组件胶水源生成器（<c>AwAUI.Generators</c> 与 <c>.awaui</c> 编译器）
/// 生成的 <see cref="Component.PropsEqual(Component)"/> 始终返回 <c>false</c>，使父组件重建时每次都会采纳 Props 并重建本组件，
/// 而无需手写 <c>PropsEqual</c>。生成的 <c>AdoptProps</c>（与 <c>CanAdoptProps</c>）仍照常生成。
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class AlwaysRebuildAttribute : Attribute
{
}

/// <summary>
/// 标记在组件的属性或字段上：指示组件胶水源生成器（<c>AwAUI.Generators</c> 与 <c>.awaui</c> 编译器）在生成
/// <see cref="Component.PropsEqual(Component)"/> 时忽略该成员的比较（例如仅作为回调、渲染委托或非视觉上下文的 Prop）。
/// 该成员仍会由生成的 <c>AdoptProps</c> 照常拷贝，以便因其他 Prop 变化而重建时获得最新值。
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
public sealed class PropIgnoreAttribute : Attribute
{
}
