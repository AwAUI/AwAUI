using System;
using System.Collections.Generic;
using AwAUI.Diagnostics.Inspection;

namespace AwAUI.UI;

/// <summary>
/// <c>Components</c> 域（design/20）在 UI 层的实现：从元素树的 <see cref="Element.Owner"/> 还原存活组件树，
/// 并把 <see cref="ComponentSourceMap"/> 中登记的源码位置带给协议。
/// <para>
/// 组件 id 复用 <see cref="ElementInspectableTree"/> 的 <c>ObjectRegistry</c>，因此与 Tree 域的
/// <c>node.componentId</c> 完全一致。State / Props 的读取留给后续的组件检查实现，这里先返回空快照，
/// 但源码位置与父子关系已经可用。
/// </para>
/// </summary>
internal sealed class ElementComponentInspector : ComponentInspector
{
    readonly UIRoot _root;
    readonly ElementInspectableTree _tree;

    public ElementComponentInspector(UIRoot root, ElementInspectableTree tree)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _tree = tree ?? throw new ArgumentNullException(nameof(tree));
    }

    public override IReadOnlyList<ComponentNodeInfo> GetTree(int depth = -1)
    {
        var components = new List<Component>();
        var rootNodeIds = new Dictionary<Component, long>();
        Collect(components, rootNodeIds);
        if (components.Count == 0) return Array.Empty<ComponentNodeInfo>();

        var index = new Dictionary<Component, int>(components.Count);
        for (int i = 0; i < components.Count; i++) index[components[i]] = i;

        var children = new Dictionary<Component, List<Component>>();
        var roots = new List<Component>();
        foreach (var component in components)
        {
            var parent = component.ParentComponent;
            if (parent is not null && index.ContainsKey(parent))
            {
                if (!children.TryGetValue(parent, out var list)) children[parent] = list = new List<Component>();
                list.Add(component);
            }
            else
            {
                roots.Add(component);
            }
        }
        SortByDiscovery(roots, index);
        foreach (var list in children.Values) SortByDiscovery(list, index);

        int maxLevel = depth < 0 ? int.MaxValue : depth;
        var result = new List<ComponentNodeInfo>(roots.Count);
        foreach (var root in roots) result.Add(BuildNode(root, 0, maxLevel, children, rootNodeIds));
        return result;
    }

    /// <summary>State 快照（零反射，来自源生成或手写的 <see cref="Component.CollectDiagnosticState"/>）；未知组件返回 null。</summary>
    public override IReadOnlyList<ComponentValueInfo>? GetState(long componentId)
    {
        if (_tree.FindComponent(componentId) is not { } component) return null;
        var entries = new List<ComponentDiagnosticEntry>();
        component.InvokeCollectDiagnosticState(entries);
        return ToValueInfos(entries);
    }

    /// <summary>Props 快照（零反射，来自源生成或手写的 <see cref="Component.CollectDiagnosticProps"/>）；未知组件返回 null。</summary>
    public override IReadOnlyList<ComponentValueInfo>? GetProps(long componentId)
    {
        if (_tree.FindComponent(componentId) is not { } component) return null;
        var entries = new List<ComponentDiagnosticEntry>();
        component.InvokeCollectDiagnosticProps(entries);
        return ToValueInfos(entries);
    }

    static IReadOnlyList<ComponentValueInfo> ToValueInfos(List<ComponentDiagnosticEntry> entries)
    {
        if (entries.Count == 0) return Array.Empty<ComponentValueInfo>();
        var list = new ComponentValueInfo[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            list[i] = new ComponentValueInfo(e.Name, e.TypeName, e.Value);
        }
        return list;
    }

    public override SourceLocation? GetSourceLocation(long componentId) =>
        _tree.FindComponent(componentId) is { } component && ComponentSourceMap.TryGetSourceLocation(component, out var location)
            ? location.ToSourceLocation()
            : null;

    /// <summary>
    /// 按元素树的先序遍历收集存活组件（第一次出现的元素决定该组件的顺序），同时记录每个组件产出的第一个顶层元素，
    /// 并补齐没有元素的祖先组件。
    /// </summary>
    void Collect(List<Component> order, Dictionary<Component, long> rootNodeIds)
    {
        var seen = new HashSet<Component>();
        var stack = new Stack<Element>();
        stack.Push(_root.RootElement);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            if (UIDevTools.IsInternalElement(element)) continue;
            if (element.Owner is { } owner)
            {
                Add(owner);
                if (!rootNodeIds.ContainsKey(owner) &&
                    (element.Parent is null || !ReferenceEquals(element.Parent.Owner, owner)))
                    rootNodeIds[owner] = element.UniqueId;
            }
            var children = element.Children;
            for (int i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
        }
        return;

        void Add(Component component)
        {
            if (seen.Add(component)) order.Add(component);
            for (var parent = component.ParentComponent; parent is not null; parent = parent.ParentComponent)
                if (seen.Add(parent)) order.Add(parent);
        }
    }

    ComponentNodeInfo BuildNode(
        Component component, int level, int maxLevel,
        Dictionary<Component, List<Component>> children, Dictionary<Component, long> rootNodeIds)
    {
        var info = new ComponentNodeInfo(_tree.GetOrAddComponentId(component), component.GetType().Name)
        {
            RootNodeId = rootNodeIds.TryGetValue(component, out long rootNodeId) ? rootNodeId : 0,
            Source = ComponentSourceMap.TryGetSourceLocation(component, out var location) ? location.ToSourceLocation() : null,
        };
        if (children.TryGetValue(component, out var list))
        {
            info.ChildCount = list.Count;
            if (level < maxLevel)
            {
                var nodes = new List<ComponentNodeInfo>(list.Count);
                foreach (var child in list) nodes.Add(BuildNode(child, level + 1, maxLevel, children, rootNodeIds));
                info.Children = nodes;
            }
        }
        return info;
    }

    static void SortByDiscovery(List<Component> list, Dictionary<Component, int> index)
    {
        if (list.Count < 2) return;
        list.Sort((a, b) => index[a].CompareTo(index[b]));
    }
}
