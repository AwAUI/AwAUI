using System;
using System.Collections.Generic;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.Diagnostics.Inspection;

/// <summary>
/// 组件树中的单个组件实例快照（design/20 <c>Components.getTree</c> 的 <c>ComponentNode</c>）。
/// </summary>
public sealed class ComponentNodeInfo
{
    public ComponentNodeInfo(long id, string type)
    {
        Id = id;
        Type = type ?? throw new ArgumentNullException(nameof(type));
    }

    /// <summary>组件实例的稳定标识（正整数，不超过 2^53−1）。</summary>
    public long Id { get; }

    /// <summary>组件类型名（如 <c>Counter</c>）。</summary>
    public string Type { get; }

    /// <summary>可选的协调 key。</summary>
    public string? Key { get; set; }

    /// <summary>该组件产生的根元素节点 id；没有为 0。</summary>
    public long RootNodeId { get; set; }

    /// <summary>组件定义的源码位置（如 <c>.awaui</c> 文件、行、列）；不可得时为 null。</summary>
    public SourceLocation? Source { get; set; }

    /// <summary>直接子组件数量。</summary>
    public int ChildCount { get; set; }

    /// <summary>已展开的直接子组件；未展开或达到深度上限时为 null。</summary>
    public IReadOnlyList<ComponentNodeInfo>? Children { get; set; }
}

/// <summary>
/// 组件的 Props 或 State 条目快照（design/20 <c>Components</c> 域的 <c>Value</c>）。
/// </summary>
public sealed class ComponentValueInfo
{
    public ComponentValueInfo(string name, string type, string preview)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Type = type ?? throw new ArgumentNullException(nameof(type));
        Preview = preview ?? string.Empty;
    }

    /// <summary>字段或属性名。</summary>
    public string Name { get; }

    /// <summary>值类型名。</summary>
    public string Type { get; }

    /// <summary>人类可读的值预览。</summary>
    public string Preview { get; }

    /// <summary>是否可通过协议编辑。</summary>
    public bool Editable { get; set; }

    /// <summary>是否可继续展开子字段。</summary>
    public bool Expandable { get; set; }

    /// <summary>可展开值的句柄。</summary>
    public string? Handle { get; set; }
}

/// <summary>
/// 组件检查接缝：<c>Components</c> 域（design/20 <c>Components</c>）的数据源。UI 层实现派生类，
/// 赋给 <see cref="DevToolsTarget.Components"/>。Diagnostics 不依赖 UI 层，只通过本抽象类读取组件树、状态、属性与源码位置。
/// </summary>
public abstract class ComponentInspector
{
    internal DevToolsTarget? Owner;

    /// <summary>所属目标（赋给 <see cref="DevToolsTarget.Components"/> 后设置）。</summary>
    public DevToolsTarget? Target => Owner;

    /// <summary>返回顶层组件节点列表；<paramref name="depth"/> 为 -1 表示展开整棵组件树。</summary>
    public abstract IReadOnlyList<ComponentNodeInfo> GetTree(int depth = -1);

    /// <summary>返回指定组件的 State 快照；组件不存在时返回 null。</summary>
    public abstract IReadOnlyList<ComponentValueInfo>? GetState(long componentId);

    /// <summary>返回指定组件的 Props 快照；组件不存在时返回 null。</summary>
    public abstract IReadOnlyList<ComponentValueInfo>? GetProps(long componentId);

    /// <summary>返回指定组件的源码位置（如 <c>.awaui</c> 文件与行列）；不可得时返回 null。</summary>
    public virtual SourceLocation? GetSourceLocation(long componentId) => null;

    /// <summary>组件是否存在于当前树中。默认通过 <see cref="GetState"/> / <see cref="GetProps"/> 判断，派生类可覆盖为更廉价的查找。</summary>
    public virtual bool ContainsComponent(long componentId) => GetState(componentId) != null || GetProps(componentId) != null;
}
