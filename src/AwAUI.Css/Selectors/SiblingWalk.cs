using System;
using System.Collections.Generic;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Selectors;

// 只在树和状态冻结的重算批次内使用。每条查询记录一个已完成的兄弟位置，
// 通过实际兄弟链上的引用相等证明可以复用。不依赖父节点指针或遍历顺序来断定相邻。
internal sealed class SiblingWalk
{
    const int MaxKeys = 64;
    const int MaxSuspended = 16;
    const int MaxIndexedNodes = 32768;
    const int MinStride = 16;
    Entry[] _entries = new Entry[8];
    int _used;

    // 深度优先重算时，子行也可能匹配外层行的选择器。只在切换兄弟组时暂存旧位置。
    // 查询槽在批内不移动、不淘汰，因此槽号同时限定了选择器和标签。
    struct Suspended
    {
        public int Slot;
        public StyleElement? Parent;
        public Entry Position;
    }
    Suspended[]? _suspended;
    int _next;

    // 乱序或交错访问时，按固定间隔记下已经走过的位置。只有整次查询成功结束，
    // 且能证明这些锚点的后缀结果相同时，才写入结果缓存。每批最多额外保存 4096 项。
    const int SuffixStride = 8;
    const int MaxSuffixPoints = MaxIndexedNodes / SuffixStride;
    List<StyleElement>? _suffix;
    int _savedSuffixes;

    internal bool CanSampleSuffix => _savedSuffixes < MaxSuffixPoints;

    // 交错组超过暂存容量后，保留局部 :has 的连续区间。只有同一选择器和同一父组
    // 才能取回，复用时仍须验证具体的起点。不为普通顺序、逆序或小规模嵌套分配。
    Dictionary<HasMatchCache.Key, Entry>? _overflow;

    void RememberOverflow(in Entry position)
    {
        if (position.Key is not HasSelector selector || position.Anchor?.Parent is not { } parent) return;
        var saved = _overflow ??= new();
        if (saved.Count < MaxIndexedNodes / MinStride) saved[new(selector, parent)] = position;
    }

    internal Entry ResumeFollowing(object key, StyleElement row)
    {
        var prior = Resume(key, row);
        if (prior.Anchor is null && _overflow is { Count: > 0 } saved && key is HasSelector selector
            && row.Parent is { } parent && saved.Remove(new(selector, parent), out var match)) return match;
        return prior;
    }

    internal bool SampleSuffix(StyleElement row, int distance)
    {
        if (distance > MaxIndexedNodes || distance % SuffixStride != 0) return false;
        var points = _suffix ??= new();
        // 之前中途耗尽预算的搜索可能留下未提交的位置。
        if (distance == SuffixStride) points.Clear();
        points.Add(row);
        return true;
    }

    internal void SaveSuffix(HasMatchCache batch, HasSelector selector, int reusable, bool hit)
    {
        var points = _suffix!;
        int count = Math.Min(points.Count, reusable / SuffixStride);
        count = Math.Min(count, MaxSuffixPoints - _savedSuffixes);
        for (int i = 0; i < count; i++) batch.Set(selector, points[i], hit);
        _savedSuffixes += count;
        points.Clear();
    }

    // 有历史锚点却仍需长距离扫描时才尝试建表。名次与前缀共用一张有界表，名次优先。
    object? _indexed;
    string? _indexedTag;
    StyleElement? _indexedParent;
    Dictionary<StyleElement, int>? _ranks;

    internal readonly record struct Entry(object Key, string? Tag, StyleElement? Anchor, int Rank, StyleElement? Witness)
    {
        public override string ToString() => nameof(Entry);
    }

    // 只为最近一次完整计数保留一个逆序游标。直接定位槽位，其他查询无需再遍历槽表。
    int _reverseSlot = -1;
    internal bool HasVerifiedPrefix => _reverseSlot >= 0;

    internal void StoreVerifiedPrefix(NthSelector key, StyleElement row, int rank, StyleElement previous)
        => _reverseSlot = Store(new(key, null, row, rank, previous));

    internal bool TryAdvanceReverse(NthSelector key, StyleElement row, out int rank)
    {
        if (HasVerifiedPrefix)
        {
            ref var prior = ref _entries[_reverseSlot];
            // 必须是同一条查询，且正好访问上次沿兄弟链读到的直接前驱。
            if (ReferenceEquals(prior.Key, key) && ReferenceEquals(prior.Witness, row))
            {
                rank = prior.Rank - 1;
                if (rank == 1) _reverseSlot = -1;
                prior = prior with { Anchor = row, Rank = rank, Witness = rank > 1 ? row.PreviousSibling : null };
                return true;
            }
        }
        rank = 0;
        return false;
    }

    internal void Clear()
    {
        Array.Clear(_entries, 0, _used);
        _used = 0;
        _reverseSlot = -1;
        if (_suspended is not null) Array.Clear(_suspended);
        _next = 0;
        _overflow?.Clear();
        _suffix?.Clear();
        _savedSuffixes = 0;
        _indexed = null;
        _indexedTag = null;
        _indexedParent = null;
        _ranks?.Clear();
    }

    internal Entry Resume(object key, StyleElement row, string? tag = null)
    {
        for (int i = 0; i < _used; i++)
        {
            ref var entry = ref _entries[i];
            if (!ReferenceEquals(entry.Key, key) || !AsciiCase.EqualsIgnoreCase(entry.Tag, tag)) continue;
            var parent = row.Parent;
            var previous = entry.Anchor!.Parent;
            return ReferenceEquals(parent, previous) ? entry : SwitchGroup(i, previous, parent);
        }
        return default;
    }

    Entry SwitchGroup(int slot, StyleElement? previous, StyleElement? parent)
    {
        if (_reverseSlot == slot) _reverseSlot = -1;
        var history = _suspended ??= new Suspended[MaxSuspended];
        var old = new Suspended { Slot = slot, Parent = previous, Position = _entries[slot] };
        for (int i = 0; i < history.Length; i++)
        {
            ref var saved = ref history[i];
            if (saved.Position.Anchor is null) break;
            if (saved.Slot != slot || !ReferenceEquals(saved.Parent, parent)) continue;
            _entries[slot] = saved.Position;
            saved = old;
            return _entries[slot];
        }
        // 超出容量后按环形顺序替换，找不到就重新扫描。新位置仍需等查询成功结束才写入。
        RememberOverflow(history[_next].Position);
        history[_next] = old;
        _next = (_next + 1) % MaxSuspended;
        return default;
    }

    // 返回实际保存的槽号，超过上限时返回 -1。覆盖槽位同时撤销原有的前缀证明。
    internal int Store(in Entry entry)
    {
        for (int i = 0; i < _used; i++)
            if (ReferenceEquals(_entries[i].Key, entry.Key) && AsciiCase.EqualsIgnoreCase(_entries[i].Tag, entry.Tag))
            {
                if (_reverseSlot == i) _reverseSlot = -1;
                _entries[i] = entry;
                return i;
            }
        // 超限查询不驱逐已有项，避免第 9 / 65 个查询使整个工作集循环未命中。
        if (_used == MaxKeys)
        {
            RememberOverflow(entry);
            return -1;
        }
        if (_used == _entries.Length) Array.Resize(ref _entries, _used * 2);
        _entries[_used] = entry;
        return _used++;
    }

    // 回溯过程中也会查表，必须同时匹配查询、父节点和类型，不能借用另一种标签的名次。
    internal Dictionary<StyleElement, int>? RanksFor(NthSelector key, StyleElement row, string? tag)
        => ReferenceEquals(key, _indexed) && ReferenceEquals(row.Parent, _indexedParent)
            && AsciiCase.EqualsIgnoreCase(tag, _indexedTag) ? _ranks : null;

    // A ~ B 只保存已经求过的 B 的严格前缀，不额外遍历。左侧自身也可能有序号查询，
    // 每次读取前重新确认表的所有者，不能把后来建立的名次表当成前缀结果。
    internal bool TryGetPrefix(ComplexSelector key, StyleElement row, out bool matched)
    {
        if (ReferenceEquals(key, _indexed) && ReferenceEquals(row.Parent, _indexedParent)
            && _ranks!.TryGetValue(row, out int value))
        {
            matched = value != 0;
            return true;
        }
        matched = false;
        return false;
    }

    internal void RememberPrefix(ComplexSelector key, StyleElement row, bool matched, int scanned)
    {
        if (scanned < MinStride) return;
        if (_indexed is null)
        {
            _indexed = key;
            _indexedParent = row.Parent;
            _ranks ??= new(ReferenceEqualityComparer.Instance);
        }
        if (ReferenceEquals(key, _indexed) && ReferenceEquals(row.Parent, _indexedParent)
            && _ranks!.Count < MaxIndexedNodes / MinStride)
            _ranks[row] = matched ? 1 : 0;
    }

    // 从已知的精确名次出发扩展。每个元素的身份和标签在批次内不变，只记同一查询过滤通过的元素。
    // 不索引带组合器或需要额外扫描的过滤条件，额外读取的节点总数有上限，表外始终可以精确计数。
    internal void TryIndex(NthSelector key, StyleElement row, string? tag, int rank, bool fromEnd, ref MatchContext context)
    {
        if (_indexed is NthSelector) return;
        int remaining = 32;
        if (key.Of is { } filter && !IsBatchLocal(filter, 0, ref remaining)) return;
        if (_indexed is not null) _ranks!.Clear();
        _indexed = key;
        _indexedTag = tag;
        _indexedParent = row.Parent;
        _ranks ??= new(ReferenceEqualityComparer.Instance);
        _ranks[row] = rank;
        int left = MaxIndexedNodes - 1;
        for (int pass = 0; pass < 2 && left > 0; pass++)
        {
            bool previous = pass == 0;
            int step = previous == fromEnd ? 1 : -1;
            int value = rank;
            int gap = 0;
            var x = row;
            while (left > 0)
            {
                x = previous ? x.PreviousSibling : x.NextSibling;
                if (x is null) break;
                left--;
                gap++;
                if (tag is not null ? !AsciiCase.EqualsIgnoreCase(x.Tag, tag) : !key.MatchesFilter(x, ref context))
                    continue;
                value += step;
                // 沿物理兄弟链至少间隔 16 项才记录下一个通过过滤的位置，一张表最多 2048 项。
                if (gap < MinStride) continue;
                _ranks[x] = value;
                gap = 0;
            }
        }
    }

    // 只有局部、与锚点无关的测试才允许复用。嵌套、作用域、组合器或不认识的节点都走通用匹配。
    internal static bool IsBatchLocal(CompoundSelector compound)
    {
        int remaining = 32;
        return IsBatchLocal(compound, 0, ref remaining);
    }

    static bool IsBatchLocal(SelectorList list, int depth, ref int remaining)
    {
        for (int i = 0; i < list.Count; i++)
        {
            var s = list[i];
            if (s.Compounds.Count != 1 || !IsBatchLocal(s.Subject, depth, ref remaining)) return false;
        }
        return list.Count != 0;
    }

    static bool IsBatchLocal(CompoundSelector compound, int depth, ref int remaining)
    {
        if (depth > 4 || compound.PseudoElement is not null) return false;
        var tests = compound.Selectors;
        for (int i = 0; i < tests.Count; i++)
        {
            if (--remaining < 0) return false;
            if (tests[i] is ClassSelector or TypeSelector or IdSelector or AttributeSelector or UniversalSelector) continue;
            // 批内树和状态不变。:scope 依赖作用域，*-of-type 可能回扫兄弟，仍走通用匹配。
            if (tests[i] is PseudoClassSelector pc && (pc.IsStatePseudoClass
                || pc.PseudoClass is PseudoClass.FirstChild or PseudoClass.LastChild or PseudoClass.OnlyChild
                    or PseudoClass.Empty or PseudoClass.Root)) continue;
            if (tests[i] is not LogicalSelector logical || !IsBatchLocal(logical.Arguments, depth + 1, ref remaining)) return false;
        }
        return tests.Count != 0;
    }
}
