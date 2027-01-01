using System;
using System.Collections.Generic;

namespace AwAUI.Tailwind.Merge;

/// <summary>只记录用户追加的部分；配置项可以重用，构造合并器时才读取。</summary>
internal sealed class MergeExtensions
{
    public readonly Dictionary<string, List<string>> Themes = new(StringComparer.Ordinal);
    public readonly List<KeyValuePair<string, List<string>>> Groups = new();
    public readonly Dictionary<string, List<string>> Conflicts = new(StringComparer.Ordinal);

    public void AddGroup(string id, string[] classes)
    {
        // 同一组的多次追加仍按第一次注册该组的位置处理。
        foreach (var group in Groups)
        {
            if (group.Key != id) continue;
            group.Value.AddRange(classes);
            return;
        }
        Groups.Add(new(id, new List<string>(classes)));
    }

    public static void Append(Dictionary<string, List<string>> map, string key, string[] values)
    {
        if (!map.TryGetValue(key, out var list)) map.Add(key, list = new List<string>());
        list.AddRange(values);
    }
}

/// <summary>
/// 默认表在升级 tailwind-merge 时由 merge-config.mjs 生成。路径已经拆好，主题默认值已经展开，
/// 首次使用只还原查询树，不再创建中间定义对象。无扩展的合并器共享此只读配置，结果缓存仍各自独立。
/// </summary>
internal sealed class MergeConfig
{
    internal sealed class ClassPart
    {
        public Dictionary<string, ClassPart>? Next;
        public List<KeyValuePair<string, Func<string, bool>>>? Validators;
        public string? GroupId;
    }

    public static MergeConfig Default { get; } = new(null);

    public readonly ClassPart Root;
    public readonly Dictionary<string, string[]> Conflicts;
    public readonly Dictionary<string, string[]> ModifierConflicts;
    public readonly HashSet<string> PostfixLookups;
    public readonly HashSet<string> OrderSensitive;

    public MergeConfig(MergeExtensions? extensions)
    {
        var nodes = CreateNodes();
        Root = nodes[0];
        FillGroups(nodes, extensions);
        Conflicts = ReadConflicts(DefaultMergeConfig.Conflicts);
        ModifierConflicts = ReadConflicts(DefaultMergeConfig.ModifierConflicts);
        PostfixLookups = ReadSet(DefaultMergeConfig.PostfixLookups);
        OrderSensitive = ReadSet(DefaultMergeConfig.OrderSensitive);
        if (extensions == null) return;
        foreach (var pair in extensions.Conflicts)
        {
            Conflicts[pair.Key] = Conflicts.TryGetValue(pair.Key, out var defaults)
                ? [.. defaults, .. pair.Value] : pair.Value.ToArray();
        }
    }

    static ClassPart[] CreateNodes()
    {
        // 广度优先；每个节点一段 [子节点数, 各子节点的路径分段键...]，子节点依次编号。
        var data = DefaultMergeConfig.Children;
        var nodes = new ClassPart[DefaultMergeConfig.NodeCount];
        nodes[0] = new ClassPart();
        int pos = 0, next = 1;
        for (int i = 0; i < nodes.Length; i++)
        {
            int count = data[pos++];
            if (count == 0) continue;
            var children = new Dictionary<string, ClassPart>(count, StringComparer.Ordinal);
            nodes[i].Next = children;
            for (int j = 0; j < count; j++)
                children.Add(DefaultMergeConfig.Keys[data[pos++]], nodes[next++] = new ClassPart());
        }
        return nodes;
    }

    static void FillGroups(ClassPart[] nodes, MergeExtensions? extensions)
    {
        // 一组 = 组名键 + 三个带计数的列表：字面量节点、(节点, 校验器)、(节点, 主题键)。
        // 同名类最后注册者胜出，校验器却是首个命中者优先，故不能在全部默认组之后统一追加扩展。
        var data = DefaultMergeConfig.Groups;
        var keys = DefaultMergeConfig.Keys;
        var extra = extensions is { Groups.Count: > 0 } ? new List<KeyValuePair<string, List<string>>>(extensions.Groups) : null;
        int pos = 0;
        while (pos < data.Length)
        {
            string group = keys[data[pos++]];
            for (int n = data[pos++]; n > 0; n--) nodes[data[pos++]].GroupId = group;
            for (int n = data[pos++]; n > 0; n--)
            {
                var node = nodes[data[pos++]];
                var validate = DefaultMergeConfig.Validators[data[pos++]];
                (node.Validators ??= new()).Add(new(group, validate));
            }
            for (int n = data[pos++]; n > 0; n--)
            {
                var node = nodes[data[pos++]];
                string theme = keys[data[pos++]];
                if (extensions != null && extensions.Themes.TryGetValue(theme, out var values))
                    AddClasses(node, group, values);
            }
            if (extra == null) continue;
            for (int i = 0; i < extra.Count; i++)
            {
                if (extra[i].Key != group) continue;
                AddClasses(nodes[0], group, extra[i].Value);
                extra.RemoveAt(i);
                break;
            }
        }
        if (extra != null)
            foreach (var pair in extra) AddClasses(nodes[0], pair.Key, pair.Value);
    }

    static void AddClasses(ClassPart root, string group, List<string> values)
    {
        foreach (string value in values)
        {
            var node = root;
            if (value.Length != 0)
            {
                foreach (string part in value.Split('-'))
                {
                    node.Next ??= new(StringComparer.Ordinal);
                    if (!node.Next.TryGetValue(part, out var next)) node.Next.Add(part, next = new ClassPart());
                    node = next;
                }
            }
            node.GroupId = group;
        }
    }

    static Dictionary<string, string[]> ReadConflicts(ReadOnlySpan<ushort> data)
    {
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        int pos = 0;
        while (pos < data.Length)
        {
            string group = DefaultMergeConfig.Keys[data[pos++]];
            var conflicts = new string[data[pos++]];
            for (int i = 0; i < conflicts.Length; i++) conflicts[i] = DefaultMergeConfig.Keys[data[pos++]];
            result.Add(group, conflicts);
        }
        return result;
    }

    static HashSet<string> ReadSet(ReadOnlySpan<ushort> data)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (int key in data) result.Add(DefaultMergeConfig.Keys[key]);
        return result;
    }
}
