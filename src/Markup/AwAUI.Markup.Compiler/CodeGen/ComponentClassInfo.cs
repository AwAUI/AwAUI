using System;
using System.Collections.Generic;

namespace AwAUI.Markup.Compiler.CodeGen;

/// <summary>组件的一个 Prop 声明（用于生成 Props 胶水）。值相等。</summary>
public sealed class ComponentPropDeclaration : IEquatable<ComponentPropDeclaration>
{
    public ComponentPropDeclaration(string name, string typeName, bool isInitOnly = false, bool ignoreInEquals = false)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        TypeName = typeName ?? throw new ArgumentNullException(nameof(typeName));
        IsInitOnly = isInitOnly;
        IgnoreInEquals = ignoreInEquals;
    }

    /// <summary>属性名（不含 <c>@</c> 转义）。</summary>
    public string Name { get; }

    /// <summary>在生成的类中可书写的类型（源生成器给出 <c>global::</c> 全限定名，语法扫描给出原文）。</summary>
    public string TypeName { get; }

    /// <summary>只有 <c>init</c> 访问器：实例上无法更新，变化时组件重新挂载。</summary>
    public bool IsInitOnly { get; }

    /// <summary>标记了 <c>[PropIgnore]</c>：在生成的 <c>PropsEqual</c> 中忽略比较，但 <c>AdoptProps</c> 仍照常拷贝。</summary>
    public bool IgnoreInEquals { get; }

    public bool Equals(ComponentPropDeclaration? other) =>
        other is not null && Name == other.Name && TypeName == other.TypeName && IsInitOnly == other.IsInitOnly && IgnoreInEquals == other.IgnoreInEquals;

    public override bool Equals(object? obj) => Equals(obj as ComponentPropDeclaration);

    public override int GetHashCode() => ((Name.GetHashCode() * 31 + TypeName.GetHashCode()) * 31 + (IsInitOnly ? 1 : 0)) * 31 + (IgnoreInEquals ? 1 : 0);

    public override string ToString() => TypeName + " " + Name + (IsInitOnly ? " { init; }" : "");
}

/// <summary>
/// 语义层面的组件类信息：由源生成器根据 Roslyn 符号（<c>@code</c> 成员 + 代码后置文件 + 基类链）得出，传给代码生成；
/// 不提供时代码生成对 <c>@code</c> 做纯语法扫描（只看得到 <c>@code</c>，且假定 <c>@inherits</c> 的基类自带胶水）。值相等。
/// </summary>
public sealed class ComponentClassInfo : IEquatable<ComponentClassInfo>
{
    public ComponentClassInfo(
        IReadOnlyList<ComponentPropDeclaration> props,
        bool baseHasGlue,
        bool declaresPropsEqual = false,
        bool declaresAdoptProps = false,
        bool declaresCanAdoptProps = false,
        IReadOnlyList<string>? stateBindTargets = null,
        IReadOnlyList<string>? reactiveMembers = null,
        bool alwaysRebuild = false,
        bool isSealed = false,
        IReadOnlyList<string>? componentRefTargets = null,
        bool omitAccessibility = false,
        bool omitBaseType = false)
    {
        Props = props ?? throw new ArgumentNullException(nameof(props));
        BaseHasGlue = baseHasGlue;
        DeclaresPropsEqual = declaresPropsEqual;
        DeclaresAdoptProps = declaresAdoptProps;
        DeclaresCanAdoptProps = declaresCanAdoptProps;
        StateBindTargets = stateBindTargets ?? Array.Empty<string>();
        ReactiveMembers = reactiveMembers ?? Array.Empty<string>();
        AlwaysRebuild = alwaysRebuild;
        IsSealed = isSealed;
        ComponentRefTargets = componentRefTargets ?? Array.Empty<string>();
        OmitAccessibility = omitAccessibility;
        OmitBaseType = omitBaseType;
    }

    /// <summary>
    /// 类型为 <c>State&lt;T&gt;</c> / <c>Computed&lt;T&gt;</c> 的实例成员（简单名）：只通过 <c>成员.Value</c> 读取它们的
    /// <c>class</c> / <c>style</c> / <c>&lt;text&gt;</c> 内容表达式生成为细粒度直绑（见 <see cref="CSharpEmitOptions.DirectBindings"/>）。
    /// </summary>
    public IReadOnlyList<string> ReactiveMembers { get; }

    /// <summary>本类负责的 Props（含没有胶水的基类组件上声明的 Props）。</summary>
    public IReadOnlyList<ComponentPropDeclaration> Props { get; }

    /// <summary>基类组件自己有胶水（生成的或手写的）：生成的方法先调用基类实现。</summary>
    public bool BaseHasGlue { get; }

    /// <summary>类中（<c>@code</c> 或代码后置文件）已手写了 <c>PropsEqual</c> 重写，不再生成。</summary>
    public bool DeclaresPropsEqual { get; }

    public bool DeclaresAdoptProps { get; }

    public bool DeclaresCanAdoptProps { get; }

    /// <summary>组件类标记了 <c>[AlwaysRebuild]</c>：生成的 <c>PropsEqual</c> 始终返回 <c>false</c>。</summary>
    public bool AlwaysRebuild { get; }

    /// <summary>组件类（通过代码后置 partial 声明）为 <c>sealed</c>：<c>@inject</c> 属性生成 <c>private</c> 以避免 CS0628。</summary>
    public bool IsSealed { get; }

    /// <summary>
    /// <c>@bind</c> / <c>@bind-X</c> 的目标表达式中类型为 <c>State&lt;T&gt;</c> 的那些（去掉首尾空白后的原文）：
    /// 它们展开为 <c>Binding.Get / Binding.Set</c>，其余目标按可赋值表达式展开（<c>x = value</c>）。
    /// </summary>
    public IReadOnlyList<string> StateBindTargets { get; }

    /// <summary>
    /// 在自带可写 <c>Ref</c> 属性的组件（如 <c>Control.Ref : Ref&lt;Element&gt;</c>）上仍应绑定组件实例（走 <c>Component.SetRef</c>）的
    /// <c>@ref</c> 站点（编码为 <c>CatalogKey + "\0" + 去掉首尾空白的表达式</c>）。没有自带 <c>Ref</c> 属性的组件默认即走 <c>Component.SetRef</c>。
    /// </summary>
    public IReadOnlyList<string> ComponentRefTargets { get; }

    /// <summary>组件已有代码后置 partial 声明：生成的类头省略 <c>public</c>（仅写 <c>partial class</c>），以沿用代码后置声明的访问级别（如 <c>internal sealed partial class</c>）。</summary>
    public bool OmitAccessibility { get; }

    /// <summary>代码后置 partial 声明已指定派生自 <c>Component</c> 的基类且 <c>.awaui</c> 未写 <c>@inherits</c>：省略默认基类 <c>: global::AwAUI.UI.Component</c> 以避免 CS0263。</summary>
    public bool OmitBaseType { get; }

    public bool Equals(ComponentClassInfo? other)
    {
        if (other is null) return false;
        if (BaseHasGlue != other.BaseHasGlue || DeclaresPropsEqual != other.DeclaresPropsEqual
            || DeclaresAdoptProps != other.DeclaresAdoptProps || DeclaresCanAdoptProps != other.DeclaresCanAdoptProps
            || AlwaysRebuild != other.AlwaysRebuild || IsSealed != other.IsSealed
            || OmitAccessibility != other.OmitAccessibility || OmitBaseType != other.OmitBaseType) return false;
        if (Props.Count != other.Props.Count || StateBindTargets.Count != other.StateBindTargets.Count
            || ReactiveMembers.Count != other.ReactiveMembers.Count || ComponentRefTargets.Count != other.ComponentRefTargets.Count) return false;
        for (int i = 0; i < Props.Count; i++)
            if (!Props[i].Equals(other.Props[i])) return false;
        for (int i = 0; i < StateBindTargets.Count; i++)
            if (StateBindTargets[i] != other.StateBindTargets[i]) return false;
        for (int i = 0; i < ReactiveMembers.Count; i++)
            if (ReactiveMembers[i] != other.ReactiveMembers[i]) return false;
        for (int i = 0; i < ComponentRefTargets.Count; i++)
            if (ComponentRefTargets[i] != other.ComponentRefTargets[i]) return false;
        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as ComponentClassInfo);

    public override int GetHashCode() => (((((Props.Count * 31 + StateBindTargets.Count) * 31 + ReactiveMembers.Count) * 31 + ComponentRefTargets.Count) * 31 + (AlwaysRebuild ? 1 : 0)) * 31 + (IsSealed ? 1 : 0)) * 31 + (OmitAccessibility ? 2 : 0) + (OmitBaseType ? 1 : 0);
}
