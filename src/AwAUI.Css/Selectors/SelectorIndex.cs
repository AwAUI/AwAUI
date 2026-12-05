using System;
using System.Collections.Generic;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Selectors;

/// <summary>
/// 规则索引：按主体复合选择器中最有区分度的键（ID &gt; class &gt; 类型 &gt; part 名）分桶，
/// 查询时只取元素可能命中的桶作为候选，再逐个精确匹配（design/08「匹配性能」）。
/// </summary>
/// <typeparam name="T">随选择器存放的数据（通常是规则及其级联信息）。</typeparam>
public sealed class SelectorIndex<T>
{
    /// <summary>索引中的一项。</summary>
    public sealed class Entry
    {
        internal Entry(ComplexSelector selector, T value, int order)
        {
            Selector = selector;
            Value = value;
            Order = order;
            AncestorHashes = selector.AncestorHashes;
        }

        public ComplexSelector Selector { get; }

        public T Value { get; }

        /// <summary>加入索引的顺序（即出现顺序）。</summary>
        public int Order { get; }

        public Specificity Specificity => Selector.Specificity;

        /// <summary>内联缓存的无条件祖先哈希，匹配热路径避免再次解引用 <see cref="Selector"/>。</summary>
        internal readonly AncestorFilterHashes AncestorHashes;
    }

    enum BucketKind { Id, Class, Tag, Part, Universal }

    static readonly Comparison<Entry> ByOrderComparison = (a, b) => a.Order.CompareTo(b.Order);
    static readonly IComparer<Entry> ByOrder = Comparer<Entry>.Create(ByOrderComparison);

    /// <summary>一组桶。</summary>
    sealed class Buckets
    {
        public readonly Dictionary<string, List<Entry>> Ids = new(StringComparer.Ordinal);
        public readonly Dictionary<string, List<Entry>> Classes = new(StringComparer.Ordinal);
        public readonly Dictionary<string, List<Entry>> Tags = new(AsciiCase.Comparer);
        public readonly Dictionary<string, List<Entry>> Parts = new(StringComparer.Ordinal);
        public readonly List<Entry> Universal = new();

        public void Add(BucketKind kind, string? key, Entry entry)
        {
            switch (kind)
            {
                case BucketKind.Id: AddTo(Ids, key!, entry); break;
                case BucketKind.Class: AddTo(Classes, key!, entry); break;
                case BucketKind.Tag: AddTo(Tags, key!, entry); break;
                case BucketKind.Part: AddTo(Parts, key!, entry); break;
                default: Universal.Add(entry); break;
            }
        }

        /// <summary>追加元素可能命中的候选（未排序）。</summary>
        public void Collect(StyleElement element, List<Entry> result)
        {
            if (element.Id is { } id && Ids.TryGetValue(id, out var byId)) result.AddRange(byId);
            var classes = element.Classes;
            if (Classes.Count > 0)
            {
                for (int i = 0; i < classes.Count; i++)
                {
                    var c = classes[i];
                    if (IsDuplicate(classes, i)) continue;
                    if (Classes.TryGetValue(c, out var byClass)) result.AddRange(byClass);
                }
            }
            if (Tags.TryGetValue(element.Tag, out var byTag)) result.AddRange(byTag);
            if (Parts.Count > 0)
            {
                var parts = element.Parts;
                for (int i = 0; i < parts.Count; i++)
                {
                    if (IsDuplicate(parts, i)) continue;
                    if (Parts.TryGetValue(parts[i], out var byPart)) result.AddRange(byPart);
                }
            }
            result.AddRange(Universal);
        }
    }

    // 主体带伪元素（::before、::placeholder…，::part() 除外）的选择器只在计算对应伪元素的样式时才可能匹配，
    // 单独成组：计算普通元素时不再把它们当作候选（Tailwind 的预设样式里有几十个 ::-webkit-* / ::file-selector-button）。
    readonly Buckets _normal = new();
    readonly Buckets _pseudo = new();

    /// <summary>索引中的选择器数。</summary>
    public int Count { get; private set; }

    /// <summary>索引中是否存在带无条件祖先哈希的选择器（为 false 时可跳过祖先布隆过滤器维护）。</summary>
    internal bool HasAncestorHashes { get; private set; }

    /// <summary>落入通配桶（每个元素都要检查）的选择器数，可用于诊断索引效率。</summary>
    public int UniversalCount => _normal.Universal.Count + _pseudo.Universal.Count;

    /// <summary>加入一个选择器。</summary>
    public Entry Add(ComplexSelector selector, T value)
    {
        if (selector is null) throw new ArgumentNullException(nameof(selector));
        var entry = new Entry(selector, value, Count++);
        if (entry.AncestorHashes.H0 != 0) HasAncestorHashes = true;
        var (kind, key) = KeyOf(selector);
        (TargetsPseudoElement(selector) ? _pseudo : _normal).Add(kind, key, entry);
        return entry;
    }

    /// <summary>把列表中的每个选择器分别加入（同一规则的多个选择器各自匹配、各自带特异性）。</summary>
    public void Add(SelectorList list, T value)
    {
        if (list is null) throw new ArgumentNullException(nameof(list));
        foreach (var s in list.Selectors) Add(s, value);
    }

    static void AddTo(Dictionary<string, List<Entry>> map, string key, Entry entry)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<Entry>();
        list.Add(entry);
    }

    /// <summary>与 <see cref="SelectorMatcher.Matches(ComplexSelector, StyleElement, PseudoElementKind, HasMatchCache?)"/> 的伪元素判断一致。</summary>
    static bool TargetsPseudoElement(ComplexSelector selector)
        => selector.PseudoElement?.PseudoElement is { } pe && pe != PseudoElementKind.Part && pe != PseudoElementKind.None;

    static bool TargetsPseudoElement(PseudoElementKind pseudoElement) => pseudoElement != PseudoElementKind.None;

    static (BucketKind, string?) KeyOf(ComplexSelector selector)
    {
        var subject = selector.Subject;
        if (subject.PseudoElement is { PseudoElement: PseudoElementKind.Part } part && part.PartNames.Count > 0)
            return (BucketKind.Part, part.PartNames[0]);
        return KeyOfCompound(subject, depth: 0);
    }

    static (BucketKind, string?) KeyOfCompound(CompoundSelector compound, int depth)
    {
        string? cls = null, tag = null;
        foreach (var s in compound.Selectors)
        {
            switch (s)
            {
                case IdSelector id: return (BucketKind.Id, id.Id);
                case ClassSelector c: cls ??= c.Name; break;
                case TypeSelector t: tag ??= t.Name; break;
                // :is(A B) / :where(A B) 只有一个参数时，匹配的元素必须匹配参数的主体 B：借用 B 的键
                // （Tailwind 的 group-* / peer-* 变体都是这种形式）。多个参数时各自的键不同，不能只取其一。
                case LogicalSelector { LogicalKind: LogicalKind.Is or LogicalKind.Where, Arguments.Selectors.Count: 1 } logical when depth < 8:
                {
                    var inner = logical.Arguments.Selectors[0];
                    if (inner.PseudoElement is not null) break;
                    var (k, v) = KeyOfCompound(inner.Subject, depth + 1);
                    if (k == BucketKind.Id) return (k, v);
                    if (k == BucketKind.Class) cls ??= v;
                    else if (k == BucketKind.Tag) tag ??= v;
                    break;
                }
            }
        }
        if (cls is not null) return (BucketKind.Class, cls);
        if (tag is not null) return (BucketKind.Tag, tag);

        // `&:hover` 之类：父规则只有一个选择器时，主体必须匹配父选择器的主体，可借用其键
        if (depth < 8)
        {
            foreach (var s in compound.Selectors)
            {
                if (s is NestingSelector { Parent: { Count: 1 } parent } && parent[0].PseudoElement is null)
                {
                    var key = KeyOfCompound(parent[0].Subject, depth + 1);
                    if (key.Item1 != BucketKind.Universal) return key;
                }
            }
        }
        return (BucketKind.Universal, null);
    }

    /// <summary>收集元素的候选项（未精确匹配），按出现顺序排列。</summary>
    public void CollectCandidates(StyleElement element, List<Entry> result)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        if (result is null) throw new ArgumentNullException(nameof(result));
        int start = result.Count;
        _normal.Collect(element, result);
        _pseudo.Collect(element, result);
        SortByOrder(result, start);
    }

    /// <summary>只收集能在 <paramref name="pseudoElement"/> 上匹配的组（普通元素或伪元素）的候选，按出现顺序排列。</summary>
    internal void CollectCandidates(StyleElement element, List<Entry> result, PseudoElementKind pseudoElement)
    {
        int start = result.Count;
        (TargetsPseudoElement(pseudoElement) ? _pseudo : _normal).Collect(element, result);
        SortByOrder(result, start);
    }

    static void SortByOrder(List<Entry> result, int start)
    {
        if (result.Count - start > 1)
        {
#if NET5_0_OR_GREATER
            // 按范围排序的 List.Sort(IComparer) 每次调用都会把 comparer.Compare 包装成新的委托；Span 排序直接用缓存的委托
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(result).Slice(start, result.Count - start).Sort(ByOrderComparison);
#else
            result.Sort(start, result.Count - start, ByOrder);
#endif
        }
    }

    /// <summary>收集与元素（或其伪元素）匹配的项，按出现顺序排列。</summary>
    public void CollectMatches(StyleElement element, List<Entry> result, PseudoElementKind pseudoElement = PseudoElementKind.None)
        => CollectMatches(element, result, pseudoElement, null, null, out _);

    /// <summary>
    /// 收集匹配项，<c>:has()</c> 的结果经 <paramref name="hasCache"/> 缓存；<paramref name="evaluatedHas"/> 报告是否有含 <c>:has()</c> 的候选被求值
    /// （元素的样式因此依赖其后代或兄弟）。
    /// </summary>
    public void CollectMatches(StyleElement element, List<Entry> result, PseudoElementKind pseudoElement, HasMatchCache? hasCache, out bool evaluatedHas)
        => CollectMatches(element, result, pseudoElement, hasCache, null, out evaluatedHas);

    /// <summary>
    /// 收集匹配项，并可选地通过已同步到 <paramref name="element"/> 父元素的 <paramref name="ancestorBloom"/> 快速拒绝不可能匹配的后代/子选择器。
    /// </summary>
    internal void CollectMatches(StyleElement element, List<Entry> result, PseudoElementKind pseudoElement, HasMatchCache? hasCache,
        AncestorBloomFilter? ancestorBloom, out bool evaluatedHas)
    {
        int start = result.Count;
        CollectCandidates(element, result, pseudoElement);
        int write = start;
        evaluatedHas = false;
        for (int i = start; i < result.Count; i++)
        {
            var e = result[i];
            if (ancestorBloom is not null && e.AncestorHashes.H0 != 0 && !ancestorBloom.MayContainAll(in e.AncestorHashes))
                continue;
            bool matched;
            if (e.Selector.ContainsHas)
            {
                hasCache ??= new HasMatchCache(); // 这次收集内的候选共享一个访问预算
                matched = SelectorMatcher.Matches(e.Selector, element, pseudoElement, hasCache, out bool hasEval);
                if (hasEval) evaluatedHas = true;
            }
            else
            {
                matched = SelectorMatcher.Matches(e.Selector, element, pseudoElement, hasCache);
            }
            if (matched) result[write++] = e;
        }
        result.RemoveRange(write, result.Count - write);
    }

    static bool IsDuplicate(IReadOnlyList<string> list, int index)
    {
        var v = list[index];
        for (int j = 0; j < index; j++)
            if (string.Equals(list[j], v, StringComparison.Ordinal)) return true;
        return false;
    }
}
