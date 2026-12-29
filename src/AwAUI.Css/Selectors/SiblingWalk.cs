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

    // 有历史锚点却仍需长距离扫描时才尝试建表。名次与前缀共用一张有界表，名次优先。
    object? _indexed;
    string? _indexedTag;
    StyleElement? _indexedParent;
    Dictionary<StyleElement, int>? _ranks;

    internal readonly record struct Entry(object Key, string? Tag, StyleElement? Anchor, int Rank, StyleElement? Witness);

    internal void Clear()
    {
        Array.Clear(_entries, 0, _used);
        _used = 0;
        if (_suspended is not null) Array.Clear(_suspended);
        _next = 0;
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
        history[_next] = old;
        _next = (_next + 1) % MaxSuspended;
        return default;
    }

    internal void Store(in Entry entry)
    {
        for (int i = 0; i < _used; i++)
            if (ReferenceEquals(_entries[i].Key, entry.Key) && AsciiCase.EqualsIgnoreCase(_entries[i].Tag, entry.Tag))
            {
                _entries[i] = entry;
                return;
            }
        // 超限查询不驱逐已有项，避免第 9 / 65 个查询使整个工作集循环未命中。
        if (_used == MaxKeys) return;
        if (_used == _entries.Length) Array.Resize(ref _entries, _used * 2);
        _entries[_used++] = entry;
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
    // 不索引带组合器或动态伪类的过滤条件，额外读取的节点总数有上限，表外始终可以精确计数。
    internal void TryIndex(NthSelector key, StyleElement row, string? tag, int rank, bool fromEnd, ref MatchContext context)
    {
        if (_indexed is NthSelector) return;
        int remaining = 32;
        if (key.Of is { } filter && !StaticList(filter, 0, ref remaining)) return;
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
                if (tag is not null ? !AsciiCase.EqualsIgnoreCase(x.Tag, tag) : !SelectorMatcher.MatchesAny(key.Of!, x, ref context))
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
    internal static bool StaticTest(CompoundSelector compound)
    {
        int remaining = 32;
        return StaticCompound(compound, 0, ref remaining);
    }

    static bool StaticList(SelectorList list, int depth, ref int remaining)
    {
        for (int i = 0; i < list.Count; i++)
        {
            var s = list[i];
            if (s.Compounds.Count != 1 || !StaticCompound(s.Subject, depth, ref remaining)) return false;
        }
        return list.Count != 0;
    }

    static bool StaticCompound(CompoundSelector compound, int depth, ref int remaining)
    {
        if (depth > 4 || compound.PseudoElement is not null) return false;
        var tests = compound.Selectors;
        for (int i = 0; i < tests.Count; i++)
        {
            if (--remaining < 0) return false;
            if (tests[i] is ClassSelector or TypeSelector or IdSelector or AttributeSelector or UniversalSelector) continue;
            if (tests[i] is not LogicalSelector logical || !StaticList(logical.Arguments, depth + 1, ref remaining)) return false;
        }
        return tests.Count != 0;
    }
}
