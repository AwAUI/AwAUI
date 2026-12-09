using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Css.Animation;
using AwAUI.Css.Selectors;
using AwAUI.Css.Syntax;
using AwAUI.Css.Values;

namespace AwAUI.Css.Cascade;

// 预匹配样式共享缓存（Blink StyleSharingList / Servo Stylo StyleSharingCache）。
//
// MatchedCache 发生在「选择器匹配之后」：即便最终复用样式，仍需为每个元素执行完整的 SelectorIndex.CollectMatches、
// 祖先布隆过滤、Block 组装与排序。在同构列表/表格（例如 5,000 行 × 4 元素）中，大量兄弟元素与同构父节点下的堂兄弟元素
// 具有完全相同的（祖先等价类, 父样式, 标签, 类列表, 伪状态），在候选桶不含兄弟组合器 / 结构伪类 / :has() / 非状态伪类时，
// 它们必然匹配完全相同的规则集与级联层级，可在选择器匹配之前以 O(1) 直接复用样式。
//
// 生命周期严格限定在 BeginRecalcBatch() 批次内（批次期间树结构、属性、状态与媒体环境冻结），批次结束立即清空，
// 零常驻堆占用、不长期持有任何 StyleElement 引用。
public sealed partial class StyleEngine
{
    const int StyleSharingSets = 128;
    const int StyleSharingWays = 2;

    struct StyleSharingEntry
    {
        public int ParentEquivId;
        public int SelfEquivId;
        public ComputedStyle? ParentStyle;
        public string? Tag;
        public string? Scope;
        public IReadOnlyList<string>? Classes;
        public int StateKey;
        public ComputedStyle? Result;
        public CssPropertyId[]? AboveAnimation;
        public CssPropertyId[]? AboveTransition;
    }

    StyleSharingEntry[]? _sharingTable;
    Dictionary<StyleElement, int>? _parentEquivIds;
    StyleElement? _lastParentEl;
    int _lastParentEquivId;
    int _nextEquivId;
    bool _sharingTableDirty;

    /// <summary>测试与诊断：预匹配样式共享命中次数。</summary>
    internal long StyleSharingHits { get; private set; }

    /// <summary>测试用：开关预匹配样式共享。</summary>
    internal bool StyleSharingEnabled { get; set; } = true;

    void ResetStyleSharing()
    {
        if (_sharingTableDirty && _sharingTable is not null)
        {
            Array.Clear(_sharingTable, 0, _sharingTable.Length);
            _sharingTableDirty = false;
        }
        if (_parentEquivIds is { Count: > 0 } map)
        {
            if (map.Count > 128) _parentEquivIds = null;
            else map.Clear();
        }
        _lastParentEl = null;
        _lastParentEquivId = 0;
        _nextEquivId = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int GetOrAssignParentEquivId(StyleElement parent)
    {
        if (ReferenceEquals(parent, _lastParentEl)) return _lastParentEquivId;
        var map = _parentEquivIds ??= new Dictionary<StyleElement, int>(64, ReferenceEqualityComparer.Instance);
        if (!map.TryGetValue(parent, out int id))
            map[parent] = id = ++_nextEquivId;
        _lastParentEl = parent;
        _lastParentEquivId = id;
        return id;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint ComputeSharingHash(int parentEquivId, ComputedStyle parentStyle, string tag, string? scope, IReadOnlyList<string> classes, int stateKey)
    {
        uint h = unchecked((uint)parentEquivId * 2654435761u ^ (uint)RuntimeHelpers.GetHashCode(parentStyle));
        h = unchecked((h ^ (uint)AsciiCase.Comparer.GetHashCode(tag)) * 16777619u ^ (uint)stateKey);
        if (scope is not null)
            h = unchecked((h ^ (uint)StringComparer.Ordinal.GetHashCode(scope)) * 16777619u);
        if (classes is string[] arr)
        {
            for (int i = 0; i < arr.Length; i++)
                h = unchecked((h ^ (uint)StringComparer.Ordinal.GetHashCode(arr[i])) * 16777619u);
        }
        else
        {
            int count = classes.Count;
            for (int i = 0; i < count; i++)
                h = unchecked((h ^ (uint)StringComparer.Ordinal.GetHashCode(classes[i])) * 16777619u);
        }
        return h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool SameClasses(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (ReferenceEquals(a, b)) return true;
        int n = a.Count;
        if (n != b.Count) return false;
        if (a is string[] arrA && b is string[] arrB)
        {
            for (int i = 0; i < n; i++)
                if (!string.Equals(arrA[i], arrB[i], StringComparison.Ordinal)) return false;
            return true;
        }
        for (int i = 0; i < n; i++)
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>
    /// 在选择器匹配之前尝试 O(1) 复用兄弟或同构父节点下堂兄弟的计算样式。
    /// 返回命中样式并填充 <paramref name="levels"/>；未命中返回 null，并通过 <paramref name="slot"/> / <paramref name="parentEquivId"/>
    /// 供后续写入缓存。
    /// </summary>
    ComputedStyle? TryPreMatchShare(StyleElement element, ComputedStyle parent, CascadeLevelSink? levels,
        out int slot, out int parentEquivId)
    {
        slot = -1;
        parentEquivId = 0;
        if (_batchDepth == 0 || !StyleSharingEnabled || !MatchedCacheEnabled
            || _hasContainerRules || _scopedIndex.Count > 0 || parent.IsAnimatedSample
            || !element.CanPreMatchShare || element.IsRoot)
            return null;

        var parentEl = element.Parent;
        if (parentEl is null || !_index.CanShareStyle(element)) return null;

        parentEquivId = GetOrAssignParentEquivId(parentEl);
        var tag = element.Tag;
        var scope = element.StyleScope;
        var classes = element.Classes;
        int stateKey = (int)element.States | (element.CanBeDisabled ? 0x10000 : 0);
        uint hash = ComputeSharingHash(parentEquivId, parent, tag, scope, classes, stateKey);
        slot = (int)(hash & (StyleSharingSets - 1)) * StyleSharingWays;

        var table = _sharingTable;
        if (table is null) return null;

        for (int i = 0; i < StyleSharingWays; i++)
        {
            ref var e = ref table[slot + i];
            if (e.Result is null) break;
            if (e.ParentEquivId == parentEquivId
                && ReferenceEquals(e.ParentStyle, parent)
                && e.StateKey == stateKey
                && string.Equals(e.Scope, scope, StringComparison.Ordinal)
                && (ReferenceEquals(e.Tag, tag) || AsciiCase.EqualsIgnoreCase(e.Tag!, tag))
                && SameClasses(e.Classes!, classes))
            {
                StyleSharingHits++;
                if (i != 0)
                {
                    var hit = e;
                    table[slot + 1] = table[slot];
                    table[slot] = hit;
                    e = ref table[slot];
                }
                // 仅对有子元素的容器登记自身等价 ID，跳过大量文本叶子的字典写入
                if (element.FirstChild is not null)
                {
                    var map = _parentEquivIds ??= new Dictionary<StyleElement, int>(64, ReferenceEqualityComparer.Instance);
                    map[element] = e.SelfEquivId;
                }
                if (levels is not null)
                {
                    levels.Clear();
                    if (e.AboveAnimation is { Length: > 0 } aa) levels.AboveAnimation.AddRange(aa);
                    if (e.AboveTransition is { Length: > 0 } at) levels.AboveTransition.AddRange(at);
                }
                var cached = e.Result!;
                var previous = element.CurrentStyle;
                if (previous is null || ReferenceEquals(previous, cached) || ReferenceEquals(previous, parent))
                    return cached;
                var b = _builder;
                b.ResetGroupsFrom(cached);
                if (b.ShareEqualGroups(previous) && ReferenceEquals(cached.CustomProperties, previous.CustomProperties)
                    && cached.RootFontSize == previous.RootFontSize && cached.RootLineHeight == previous.RootLineHeight
                    && cached.Flags == previous.Flags)
                    return previous;
                return cached;
            }
        }
        return null;
    }

    void StorePreMatchShare(int slot, int parentEquivId, StyleElement element, ComputedStyle parent, ComputedStyle result,
        CssPropertyId[]? aboveAnim, CssPropertyId[]? aboveTrans)
    {
        if (_usedContainer || _evaluatedHas || (result.Flags & UncacheableFlags) != 0) return;
        var table = _sharingTable ??= new StyleSharingEntry[StyleSharingSets * StyleSharingWays];
        _sharingTableDirty = true;
        int selfEquivId = ++_nextEquivId;
        table[slot + 1] = table[slot];
        table[slot] = new StyleSharingEntry
        {
            ParentEquivId = parentEquivId,
            SelfEquivId = selfEquivId,
            ParentStyle = parent,
            Tag = element.Tag,
            Scope = element.StyleScope,
            Classes = element.Classes,
            StateKey = (int)element.States | (element.CanBeDisabled ? 0x10000 : 0),
            Result = result,
            AboveAnimation = aboveAnim,
            AboveTransition = aboveTrans,
        };
        if (element.FirstChild is not null)
        {
            var map = _parentEquivIds ??= new Dictionary<StyleElement, int>(64, ReferenceEqualityComparer.Instance);
            map[element] = selfEquivId;
        }
    }
}
