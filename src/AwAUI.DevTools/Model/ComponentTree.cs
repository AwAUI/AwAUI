using System;
using System.Collections.Generic;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;

namespace AwAUI.DevTools;

/// <summary>组件 Props / State 的单条快照。</summary>
internal sealed class ComponentValueEntry
{
    public ComponentValueEntry(string name, string type, string preview, bool editable = false)
    {
        Name = name;
        Type = type;
        Preview = preview;
        Editable = editable;
    }

    public readonly string Name;
    public readonly string Type;
    public readonly string Preview;
    public readonly bool Editable;
}

/// <summary>当前选中组件的详情快照（来自 <c>Components</c> 域或元素镜像）。</summary>
internal sealed class ComponentDetailsSnapshot
{
    public ComponentDetailsSnapshot(
        long componentId,
        string name,
        long nodeId,
        SourceLocation? source,
        IReadOnlyList<ComponentValueEntry> props,
        IReadOnlyList<ComponentValueEntry> state,
        bool protocolSupported)
    {
        ComponentId = componentId;
        Name = name;
        NodeId = nodeId;
        Source = source;
        Props = props;
        State = state;
        ProtocolSupported = protocolSupported;
    }

    public long ComponentId { get; }
    public string Name { get; }
    public long NodeId { get; }
    public SourceLocation? Source { get; set; }
    public IReadOnlyList<ComponentValueEntry> Props { get; set; }
    public IReadOnlyList<ComponentValueEntry> State { get; set; }
    public bool ProtocolSupported { get; set; }
}

/// <summary>
/// 组件页里的一个组件实例：可由 <see cref="DomNode.ComponentName"/> 推导，也可由 <c>Components.getTree</c> 协议填充。
/// </summary>
internal sealed class ComponentInstance
{
    public ComponentInstance(string name, DomNode node, ComponentInstance? parent, long componentId = 0, SourceLocation? source = null)
    {
        Name = name;
        Node = node;
        Parent = parent;
        Depth = parent is null ? 0 : parent.Depth + 1;
        ComponentId = componentId != 0 ? componentId : node.ComponentId;
        Source = source ?? node.Source;
    }

    /// <summary>组件类型名（<c>DomNode.ComponentName</c>）。</summary>
    public readonly string Name;
    /// <summary>代表这个实例的元素（该组件输出的第一个元素）。</summary>
    public readonly DomNode Node;
    /// <summary>最近的组件祖先实例；顶层为 null。</summary>
    public readonly ComponentInstance? Parent;
    /// <summary>组件嵌套深度（顶层为 0）。</summary>
    public readonly int Depth;
    /// <summary>组件实例 id（0 表示未从协议获得）。</summary>
    public long ComponentId;
    /// <summary>组件源码位置（如 <c>.awaui</c> 文件与行列）。</summary>
    public SourceLocation? Source;
    /// <summary>嵌套在本实例里的组件实例（元素树顺序）。</summary>
    public readonly List<ComponentInstance> Children = new();

    public override string ToString() => Name + " #" + Node.Id;
}

/// <summary>
/// 从元素树镜像或 <c>Components.getTree</c> 构建组件实例树。只遍历一次（迭代，深树不会耗尽栈），
/// 达到实例上限时提前停止并报告截断。
/// </summary>
internal static class ComponentTreeBuilder
{
    /// <summary>最多列出的组件实例数；超出的部分不构建。</summary>
    public const int MaxInstances = 1000;

    /// <summary>
    /// 从元素镜像构建组件实例树。<paramref name="roots"/> 接收顶层实例（元素树顺序），返回构建出的实例数；
    /// 达到 <paramref name="maxInstances"/> 时 <paramref name="truncated"/> 为 true。
    /// </summary>
    public static int Build(TreeMirror tree, int maxInstances, List<ComponentInstance> roots, out bool truncated)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (roots is null) throw new ArgumentNullException(nameof(roots));
        if (maxInstances < 0) maxInstances = 0;
        truncated = false;
        if (tree.Root is not { } root) return 0;

        int count = 0;
        // (节点, 该节点所属的最近组件实例)。先入后出 + 反向压入子节点 = 元素树顺序。
        var stack = new Stack<(DomNode Node, ComponentInstance? Current)>();
        stack.Push((root, null));
        while (stack.Count > 0)
        {
            var (node, current) = stack.Pop();
            string? name = node.ComponentName;
            if (!node.IsText && !string.IsNullOrEmpty(name) && (current is null || !string.Equals(current.Name, name, StringComparison.Ordinal)))
            {
                if (count >= maxInstances)
                {
                    truncated = true;
                    break;
                }
                var instance = new ComponentInstance(name!, node, current);
                if (current is null) roots.Add(instance);
                else current.Children.Add(instance);
                current = instance;
                count++;
            }
            if (node.Children is { } children)
                for (int i = children.Count - 1; i >= 0; i--) stack.Push((children[i], current));
        }
        return count;
    }

    public static IReadOnlyList<ComponentValueEntry> ParseValues(JsonArray? arr)
    {
        if (arr is null || arr.Count == 0) return Array.Empty<ComponentValueEntry>();
        var list = new List<ComponentValueEntry>(arr.Count);
        foreach (var item in arr)
        {
            if (item is not JsonObject o) continue;
            string? name = o.GetStringOrDefault("name");
            if (name is null) continue;
            string type = o.GetStringOrDefault("type") ?? "object";
            string preview = o.GetStringOrDefault("preview") ?? string.Empty;
            bool editable = o["editable"] is JsonBoolean b && b.GetBoolean();
            list.Add(new ComponentValueEntry(name, type, preview, editable));
        }
        return list;
    }
}
