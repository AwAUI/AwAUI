using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Css.Selectors;

namespace AwAUI.Css.Cascade;

/// <summary><c>@scope</c> 的作用域（可嵌套）：start / end 选择器与外层作用域。</summary>
internal sealed class ScopeGate
{
    public ScopeGate(CssScopeRule rule, ScopeGate? parent)
    {
        Rule = rule;
        Start = rule.Start;
        End = rule.End;
        Parent = parent;
        ContainsHas = (parent?.ContainsHas ?? false) || HasIn(Start) || HasIn(End);
    }

    static bool HasIn(SelectorList? list)
    {
        if (list is null) return false;
        foreach (var s in list.Selectors)
            if (s.ContainsHas) return true;
        return false;
    }

    /// <summary>start / end（含外层作用域）中有 <c>:has()</c>：求作用域根时求值了它，元素的样式因此依赖其他元素的后代或兄弟。</summary>
    public bool ContainsHas { get; }

    public CssScopeRule Rule { get; }

    /// <summary>scope-start；null 表示隐式作用域（树的根元素）。</summary>
    public SelectorList? Start { get; }

    /// <summary>scope-end（相对作用域根，含隐式的 <c>:where(:scope)</c> 前缀）；null 表示没有界限。</summary>
    public SelectorList? End { get; }

    public ScopeGate? Parent { get; }
}

// @scope（CSS Cascade 6 §2.5）的匹配。
//
// 作用域中的规则单独放在 _scopedIndex（及 @starting-style 的 _startingScopedIndex）中：不用 @scope 的样式表不经过这里的任何代码。
// 候选同样按主体复合选择器分桶预筛选，只有候选命中时才求元素的作用域根。
//
// 元素 E 在作用域 S 中的根：E 及其祖先中匹配 S.start 的元素 R，且 E 到 R 之间（含 E、不含 R）没有匹配 S.end 的元素（作用域界限）。
// 按祖先链递推并缓存（与 :has() 的结果缓存同一生命周期：重算批次内共享，批次外每次解析清空）：
//   roots(E) = roots(parent(E)) 中 E 不是其界限的那些 ∪ { E | E 匹配 start }
// 根列表没有变化时子元素沿用父元素的数组实例，所以同一作用域内的子树只分配一次。根按深度记录，近似度 = E 的深度 − R 的深度。
// 嵌套的 @scope：start 只在外层作用域内匹配（R 须有外层的根），start 中的 :scope 指外层的根。
public sealed partial class StyleEngine
{
    SelectorIndex<CompiledRule> _scopedIndex = new();
    SelectorIndex<CompiledRule> _startingScopedIndex = new();
    readonly List<SelectorIndex<CompiledRule>.Entry> _scopedEntries = new();

    /// <summary>一个元素在某个作用域中的根（按深度从浅到深）与元素自身的深度。</summary>
    readonly struct ScopeRoots
    {
        public ScopeRoots(int depth, RootList roots)
        {
            Depth = depth;
            Roots = roots;
        }

        public readonly int Depth;
        public readonly RootList Roots;
    }

    sealed class RootList
    {
        public static readonly RootList Empty = new(Array.Empty<StyleElement>(), Array.Empty<int>());

        public RootList(StyleElement[] elements, int[] depths)
        {
            Elements = elements;
            Depths = depths;
        }

        public readonly StyleElement[] Elements;
        public readonly int[] Depths;

        public int Count => Elements.Length;
    }

    readonly struct ScopeKey : IEquatable<ScopeKey>
    {
        public ScopeKey(ScopeGate gate, StyleElement element)
        {
            Gate = gate;
            Element = element;
        }

        public readonly ScopeGate Gate;
        public readonly StyleElement Element;

        public bool Equals(ScopeKey o) => ReferenceEquals(Gate, o.Gate) && ReferenceEquals(Element, o.Element);
        public override bool Equals(object? obj) => obj is ScopeKey k && Equals(k);
        public override int GetHashCode() => unchecked(RuntimeHelpers.GetHashCode(Gate) * -1521134295 + RuntimeHelpers.GetHashCode(Element));
    }

    readonly Dictionary<ScopeKey, ScopeRoots> _scopeRoots = new();
    readonly List<StyleElement> _scopeChain = new();
    readonly List<StyleElement> _rootScratch = new();
    readonly List<int> _depthScratch = new();

    /// <summary>作用域根缓存的生命周期与 :has() 缓存相同（见 BeginRecalcBatch）。</summary>
    void ClearScopeRoots()
    {
        if (_scopeRoots.Count > 0) _scopeRoots.Clear();
    }

    /// <summary>元素在作用域中的根（含深度）。树深度不受递归限制：按祖先链迭代，从最近的已缓存祖先往下递推。</summary>
    ScopeRoots GetScopeRoots(ScopeGate gate, StyleElement element)
    {
        if (_scopeRoots.TryGetValue(new ScopeKey(gate, element), out var cached)) return cached;
        int chainStart = _scopeChain.Count;
        StyleElement? a = element;
        ScopeRoots parent = new(-1, RootList.Empty);
        int guard = 0;
        while (a is not null)
        {
            if (_scopeRoots.TryGetValue(new ScopeKey(gate, a), out parent)) break;
            _scopeChain.Add(a);
            a = guard++ < MaxScopeDepth ? a.Parent : null;
            if (a is null) parent = new ScopeRoots(-1, RootList.Empty);
        }
        try
        {
            for (int i = _scopeChain.Count - 1; i >= chainStart; i--)
            {
                var x = _scopeChain[i];
                parent = Derive(gate, x, parent);
                _scopeRoots[new ScopeKey(gate, x)] = parent;
            }
        }
        finally
        {
            _scopeChain.RemoveRange(chainStart, _scopeChain.Count - chainStart);
        }
        return parent;
    }

    const int MaxScopeDepth = 4096;

    /// <summary>由父元素的根推出 <paramref name="x"/> 的根：去掉以 x 为界限的根，x 匹配 start 时加入 x。</summary>
    ScopeRoots Derive(ScopeGate gate, StyleElement x, ScopeRoots parent)
    {
        int depth = parent.Depth + 1;
        var inherited = parent.Roots;
        bool removed = false;
        if (gate.End is { } end && inherited.Count > 0)
        {
            for (int i = 0; i < inherited.Count; i++)
            {
                if (SelectorMatcher.MatchesInScope(end, x, inherited.Elements[i], _hasCache))
                {
                    removed = true;
                    break;
                }
            }
        }
        bool self = IsScopeStart(gate, x);
        if (!removed && !self) return new ScopeRoots(depth, inherited);
        _rootScratch.Clear();
        _depthScratch.Clear();
        for (int i = 0; i < inherited.Count; i++)
        {
            var r = inherited.Elements[i];
            if (removed && SelectorMatcher.MatchesInScope(gate.End!, x, r, _hasCache)) continue;
            _rootScratch.Add(r);
            _depthScratch.Add(inherited.Depths[i]);
        }
        if (self)
        {
            _rootScratch.Add(x);
            _depthScratch.Add(depth);
        }
        var list = _rootScratch.Count == 0 ? RootList.Empty : new RootList(_rootScratch.ToArray(), _depthScratch.ToArray());
        return new ScopeRoots(depth, list);
    }

    /// <summary><paramref name="x"/> 是否是作用域的根：匹配 start（隐式作用域为树的根元素）；嵌套时 x 须在外层作用域内，start 中的 :scope 指外层的根。</summary>
    bool IsScopeStart(ScopeGate gate, StyleElement x)
    {
        if (gate.Parent is { } outer)
        {
            var outerRoots = GetScopeRoots(outer, x).Roots;
            if (outerRoots.Count == 0) return false;
            if (gate.Start is null) return ReferenceEquals(outerRoots.Elements[outerRoots.Count - 1], x);
            for (int i = outerRoots.Count - 1; i >= 0; i--)
                if (SelectorMatcher.MatchesInScope(gate.Start, x, outerRoots.Elements[i], _hasCache)) return true;
            return false;
        }
        return gate.Start is null ? x.Parent is null : SelectorMatcher.MatchesInScope(gate.Start, x, null, _hasCache);
    }

    /// <summary>
    /// 收集作用域规则中与元素匹配的项：对每个候选按作用域根由近到远尝试，第一个匹配的根给出近似度。
    /// 同一规则的多个选择器（或多个根）都命中时取（特异性高，其次近似度小）的那个。
    /// </summary>
    void CollectScopedBlocks(StyleElement element, ComputedStyle? parentStyle, PseudoElementKind pseudo, StyleMatchRecord? record, bool startingStyle, AncestorBloomFilter? bloom)
    {
        var entries = _scopedEntries;
        entries.Clear();
        _scopedIndex.CollectCandidates(element, entries, pseudo);
        if (startingStyle && _startingScopedIndex.Count > 0)
        {
            int before = entries.Count;
            _startingScopedIndex.CollectCandidates(element, entries, pseudo);
            if (entries.Count > before)
                entries.Sort(static (a, b) => a.Value.Order != b.Value.Order ? a.Value.Order.CompareTo(b.Value.Order) : a.Order.CompareTo(b.Order));
        }
        if (entries.Count == 0) return;
        CompiledRule? last = null;
        int lastFirstBlock = -1;
        foreach (var e in entries)
        {
            if (bloom is not null && e.AncestorHashes.H0 != 0 && !bloom.MayContainAll(in e.AncestorHashes)) continue;
            var rule = e.Value;
            if (rule.Media is { } gate && !gate.Evaluate(_mediaGeneration, Environment.Media)) continue;
            if (rule.Container is { } cg && !EvaluateContainer(cg, element, pseudo, parentStyle)) continue;
            var scope = rule.Scope!;
            if (scope.ContainsHas) _evaluatedHas = true;
            var roots = GetScopeRoots(scope, element);
            var list = roots.Roots;
            int proximity = -1;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                bool matched;
                if (e.Selector.ContainsHas)
                {
                    matched = SelectorMatcher.Matches(e.Selector, element, pseudo, _hasCache, list.Elements[i], out bool hasEval);
                    if (hasEval) _evaluatedHas = true;
                }
                else
                {
                    matched = SelectorMatcher.Matches(e.Selector, element, pseudo, _hasCache, list.Elements[i]);
                }
                if (matched)
                {
                    proximity = roots.Depth - list.Depths[i];
                    break;
                }
            }
            if (proximity < 0) continue;
            if (ReferenceEquals(rule, last))
            {
                MatchedRule? better = null;
                for (int i = lastFirstBlock; i < _blockCount; i++)
                {
                    ref var b = ref _blockBuf[i];
                    int s = e.Specificity.CompareTo(b.Specificity);
                    if (s > 0 || (s == 0 && proximity < b.Proximity))
                    {
                        b.Specificity = e.Specificity;
                        b.Proximity = proximity;
                        if (_recordingBlocks)
                        {
                            ref var info = ref _blockRecords[i];
                            info.Selector = e.Selector;
                            if (info.Record is not null) info.Record = better ??= CreateRecord(rule, e.Specificity, e.Selector);
                        }
                    }
                }
                continue;
            }
            last = rule;
            lastFirstBlock = _blockCount;
            AddRuleBlocks(rule, e.Specificity, e.Selector, record is not null, proximity);
        }
    }
}
