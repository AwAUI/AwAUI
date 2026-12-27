using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.Css.Selectors;

/// <summary>
/// 预计算的复杂选择器祖先哈希集合（至多 4 个无条件祖先键，按 ID &gt; Class &gt; Tag 优先级筛选去重）。
/// 0 表示空槽位；所有有效哈希均保证非零，因此 <see cref="H0"/> == 0 即表示无祖先过滤条件。
/// </summary>
internal readonly struct AncestorFilterHashes
{
    public readonly uint H0;
    public readonly uint H1;
    public readonly uint H2;
    public readonly uint H3;

    public AncestorFilterHashes(uint h0, uint h1, uint h2, uint h3)
    {
        H0 = h0;
        H1 = h1;
        H2 = h2;
        H3 = h3;
    }

    public bool IsEmpty => H0 == 0;

    public int Count => H0 == 0 ? 0 : H1 == 0 ? 1 : H2 == 0 ? 2 : H3 == 0 ? 3 : 4;

    /// <summary>
    /// 从复杂选择器中提取所有<strong>必须出现在元素严格祖先上</strong>的无条件 ID / Class / Tag 哈希。
    /// <para>
    /// 正确性不变量（零假阴性）：
    /// <list type="bullet">
    /// <item><c>::part()</c> 的祖先沿 <see cref="StyleElement.PartHost"/> 向上，不一定是 <see cref="StyleElement.Parent"/>，直接跳过。</item>
    /// <item>自右向左遍历复合选择器时，节点仅在紧跟其右侧的组合器为 <see cref="Combinator.Descendant"/> 或 <see cref="Combinator.Child"/> 时才必为目标元素的严格祖先；
    /// 跨越 <see cref="Combinator.NextSibling"/> / <see cref="Combinator.SubsequentSibling"/> 的节点是兄弟或叔伯，绝不提取（但其再往左跨越后代/子组合器的节点仍必为共同祖先）。</item>
    /// <item>绝不从 <c>:not()</c>、多分支 <c>:is()</c>/<c>:where()</c>、<c>:has()</c> 或多选择器父规则的 <c>&amp;</c> 中提取。</item>
    /// </list>
    /// </para>
    /// </summary>
    public static AncestorFilterHashes Extract(ComplexSelector selector)
    {
        if (selector.PseudoElement?.PseudoElement == PseudoElementKind.Part)
            return default;
        var collector = new HashCollector();
        int budget = 32;
        CollectFromComplex(selector, alreadyOnAncestor: false, depth: 0, ref budget, ref collector);
        return collector.Build();
    }

    static void CollectFromComplex(ComplexSelector selector, bool alreadyOnAncestor, int depth, ref int budget, ref HashCollector collector)
    {
        if (collector.IsFull) return;
        var compounds = selector.Compounds;
        var combinators = selector.Combinators;
        int last = compounds.Count - 1;
        for (int i = last; i >= 0; i--)
        {
            var compound = compounds[i];
            if (compound.PseudoElement is { PseudoElement: PseudoElementKind.Part }) return;

            // i == last：继承调用方状态（顶层为 false，从祖先内的单参数 :is()/& 递归进来为 true）。
            // i < last：Combinators[i] 连接 Compounds[i] 与 Compounds[i + 1]。
            // 由归纳法：当前节点的所有严格祖先都是目标元素的严格祖先；
            // 仅当跨过 Descendant / Child 到达 Compounds[i] 时，Compounds[i] 本身必为严格祖先；
            // 跨过 NextSibling / SubsequentSibling 到达的是兄弟或叔伯，本身不是祖先（但它的祖先仍是共同祖先）。
            bool isAncestor = i == last
                ? alreadyOnAncestor
                : combinators[i] is Combinator.Descendant or Combinator.Child;

            var simples = compound.Selectors;
            for (int j = 0; j < simples.Count; j++)
            {
                var simple = simples[j];
                switch (simple)
                {
                    case IdSelector id when isAncestor:
                        if (id.Id is { Length: > 0 }) collector.AddId(AncestorBloomFilter.HashId(id.Id));
                        break;
                    case ClassSelector cls when isAncestor:
                        if (cls.Name is { Length: > 0 }) collector.AddClass(AncestorBloomFilter.HashClass(cls.Name));
                        break;
                    case TypeSelector type when isAncestor:
                        if (type.Name is { Length: > 0 }) collector.AddTag(AncestorBloomFilter.HashTag(type.Name));
                        break;
                    case LogicalSelector { LogicalKind: LogicalKind.Is or LogicalKind.Where, Arguments.Selectors.Count: 1 } logical
                        when depth < 8 && budget > 0:
                    {
                        var inner = logical.Arguments.Selectors[0];
                        if (inner.PseudoElement is null)
                        {
                            budget--;
                            CollectFromComplex(inner, isAncestor, depth + 1, ref budget, ref collector);
                        }
                        break;
                    }
                    case NestingSelector { Parent: { Count: 1 } parent } when depth < 8 && budget > 0:
                    {
                        var inner = parent[0];
                        if (inner.PseudoElement is null)
                        {
                            budget--;
                            CollectFromComplex(inner, isAncestor, depth + 1, ref budget, ref collector);
                        }
                        break;
                    }
                }
                if (collector.IsFull) return;
            }
        }
    }

    /// <summary>栈上无分配收集器：分别按 ID / Class / Tag 保留最多 4 个去重哈希，最终按 ID &gt; Class &gt; Tag 装入 4 槽。</summary>
    ref struct HashCollector
    {
        uint _id0, _id1, _id2, _id3;
        int _idCount;
        uint _cls0, _cls1, _cls2, _cls3;
        int _clsCount;
        uint _tag0, _tag1, _tag2, _tag3;
        int _tagCount;

        public bool IsFull => _idCount >= 4;

        public void AddId(uint h) => Add(ref _id0, ref _id1, ref _id2, ref _id3, ref _idCount, h);
        public void AddClass(uint h) => Add(ref _cls0, ref _cls1, ref _cls2, ref _cls3, ref _clsCount, h);
        public void AddTag(uint h) => Add(ref _tag0, ref _tag1, ref _tag2, ref _tag3, ref _tagCount, h);

        static void Add(ref uint s0, ref uint s1, ref uint s2, ref uint s3, ref int count, uint h)
        {
            if (count >= 4) return;
            if ((count > 0 && s0 == h) || (count > 1 && s1 == h) || (count > 2 && s2 == h)) return;
            switch (count++)
            {
                case 0: s0 = h; break;
                case 1: s1 = h; break;
                case 2: s2 = h; break;
                default: s3 = h; break;
            }
        }

        public AncestorFilterHashes Build()
        {
            uint r0 = 0, r1 = 0, r2 = 0, r3 = 0;
            int n = 0;
            Append(ref r0, ref r1, ref r2, ref r3, ref n, _id0, _id1, _id2, _id3, _idCount);
            Append(ref r0, ref r1, ref r2, ref r3, ref n, _cls0, _cls1, _cls2, _cls3, _clsCount);
            Append(ref r0, ref r1, ref r2, ref r3, ref n, _tag0, _tag1, _tag2, _tag3, _tagCount);
            return new AncestorFilterHashes(r0, r1, r2, r3);
        }

        static void Append(ref uint r0, ref uint r1, ref uint r2, ref uint r3, ref int n,
            uint s0, uint s1, uint s2, uint s3, int count)
        {
            for (int i = 0; i < count && n < 4; i++)
            {
                uint h = i switch { 0 => s0, 1 => s1, 2 => s2, _ => s3 };
                if ((n > 0 && r0 == h) || (n > 1 && r1 == h) || (n > 2 && r2 == h)) continue;
                switch (n++)
                {
                    case 0: r0 = h; break;
                    case 1: r1 = h; break;
                    case 2: r2 = h; break;
                    default: r3 = h; break;
                }
            }
        }
    }
}

/// <summary>
/// 计数型祖先布隆过滤器（Blink / Servo / Stylo 风格）：维护当前元素严格祖先链上所有 Tag（ASCII 小写）、Id 与 Class 的集合，
/// 用 O(1) 位掩码测试快速拒绝不可能匹配的后代/子选择器，严格保证<strong>零假阴性</strong>。
/// <para>
/// 内部使用 1024 槽位字节计数器（饱和于 <see cref="byte.MaxValue"/>，永不回绕为 0）与 128 字节位掩码（<c>ulong[16]</c>），
/// 每次查询只需 1–2 次 L1 缓存内的位测试。<see cref="SyncToParentOf"/> 维护祖先栈并自动按最小公共祖先（LCA）增量同步：
/// 深度优先遍历中同级兄弟 0 操作、进入子级 1 次 <see cref="Push"/>、回退 1 层 1 次 <see cref="Pop()"/>，随机跳转亦严格正确。
/// </para>
/// </summary>
public sealed class AncestorBloomFilter
{
    const int SlotBits = 10;
    const int SlotCount = 1 << SlotBits; // 1024 slots (1 KB counts + 128 B bitmask)
    const uint SlotMask = SlotCount - 1;
    const int WordCount = SlotCount / 64; // 16 ulongs = 128 bytes

    const uint FnvOffset = 2166136261u;
    const uint FnvPrime = 16777619u;
    const uint SaltTag = 0x9E3779B9u;
    const uint SaltClass = 0x85EBCA6Bu;
    const uint SaltId = 0xC2B2AE35u;

    readonly byte[] _counts = new byte[SlotCount];
    readonly ulong[] _bits = new ulong[WordCount];
    readonly byte[] _attrCounts = new byte[64];
    ulong _attrBits;
    int _unknownAttrDepth;
    readonly List<StyleElement> _stack = new();
    readonly List<int> _hashOffsets = new();
    readonly List<uint> _pushedHashes = new();
    readonly List<ulong> _pushedAttrMasks = new();
    readonly List<StyleElement> _pending = new();
    bool _dirty;
    bool _hasSaturated;
    bool _hasSaturatedAttr;

    // 按稳定 class 数组实例与标签字符串引用缓存预计算哈希（不持有 StyleElement 引用）
    const int ClassHashCacheSize = 256;
    const int TagHashCacheSize = 64;
    struct ClassHashSlot
    {
        public string[]? Key;
        public uint Single;
        public uint[]? Many;
    }
    struct TagHashSlot
    {
        public string? Key;
        public uint Hash;
    }
    ClassHashSlot[]? _classHashCache;
    TagHashSlot[]? _tagHashCache;

    /// <summary>当前过滤器中包含的祖先层数。</summary>
    public int Depth => _stack.Count;

    /// <summary>当前所有严格祖先的 <see cref="StyleElement.AttributeNameFilter"/> 的并集（任一祖先未知时为全 1）。</summary>
    internal ulong AncestorAttributeMask => _unknownAttrDepth > 0 ? ulong.MaxValue : _attrBits;

    /// <summary>累计通过本过滤器检验的有祖先约束的候选次数（诊断与测试）。</summary>
    internal long BloomChecks { get; private set; }

    /// <summary>累计被本过滤器快速拒绝的候选次数（诊断与测试）。</summary>
    internal long BloomRejections { get; private set; }

    /// <summary>重置诊断计数。</summary>
    internal void ResetStats()
    {
        BloomChecks = 0;
        BloomRejections = 0;
    }

    /// <summary>清空祖先栈与过滤器计数（不持有任何元素引用）。</summary>
    public void Reset()
    {
        int count = _stack.Count;
        if (_dirty)
        {
            // 非批处理/浅层树快速归零：直接按已保存的哈希槽位逆向递减，完全免去二次字符串哈希与 1152 字节清零
            if (!_hasSaturated && !_hasSaturatedAttr && _pushedHashes.Count <= 96 && _pushedAttrMasks.Count <= 32)
            {
                var hashes = CollectionsMarshal.AsSpan(_pushedHashes);
                for (int i = hashes.Length - 1; i >= 0; i--)
                    RemoveHash(hashes[i]);
                var attrMasks = CollectionsMarshal.AsSpan(_pushedAttrMasks);
                for (int i = attrMasks.Length - 1; i >= 0; i--)
                    RemoveAttrMask(attrMasks[i]);
                _pushedHashes.Clear();
                _pushedAttrMasks.Clear();
                _hashOffsets.Clear();
                _stack.Clear();
                _dirty = false;
                return;
            }
            ClearBuffers();
        }
        if (count > 0) _stack.Clear();
        if (_hashOffsets.Count > 0) _hashOffsets.Clear();
        if (_pushedHashes.Count > 0) _pushedHashes.Clear();
        if (_pushedAttrMasks.Count > 0) _pushedAttrMasks.Clear();
    }

    /// <summary>将一个祖先元素压入过滤器（加入其 Tag、Id、所有 Class 与属性名指纹）。</summary>
    public void Push(StyleElement element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        _stack.Add(element);
        _hashOffsets.Add(_pushedHashes.Count);
        ulong attrMask = element.AttributeNameFilter;
        _pushedAttrMasks.Add(attrMask);
        AddAttrMask(attrMask);
        AddElement(element);
    }

    /// <summary>弹出栈顶祖先元素并从过滤器中移除其计数（直接回放已保存哈希，不再重算字符串哈希）。</summary>
    public void Pop()
    {
        int last = _stack.Count - 1;
        if (last < 0) return;
        _stack.RemoveAt(last);
        int start = _hashOffsets[last];
        _hashOffsets.RemoveAt(last);
        ulong attrMask = _pushedAttrMasks[last];
        _pushedAttrMasks.RemoveAt(last);
        RemoveAttrMask(attrMask);
        var hashes = CollectionsMarshal.AsSpan(_pushedHashes);
        for (int i = hashes.Length - 1; i >= start; i--)
            RemoveHash(hashes[i]);
        _pushedHashes.RemoveRange(start, hashes.Length - start);
        if (last == 0 && (_hasSaturated || _hasSaturatedAttr)) ClearBuffers();
    }

    /// <summary>从过滤器中移除指定祖先元素（若它位于栈顶则同步出栈）。</summary>
    public void Pop(StyleElement element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        int last = _stack.Count - 1;
        if (last >= 0 && ReferenceEquals(_stack[last], element))
        {
            Pop();
            return;
        }
        RemoveAttrMask(element.AttributeNameFilter);
        RemoveElement(element);
        if (_stack.Count == 0 && (_hasSaturated || _hasSaturatedAttr)) ClearBuffers();
    }

    /// <summary>重置并从 <paramref name="element"/> 的严格祖先链（根到 <see cref="StyleElement.Parent"/>）重建过滤器。</summary>
    public void BuildFromAncestors(StyleElement element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        Reset();
        var parent = element.Parent;
        if (parent is null) return;
        _pending.Clear();
        try
        {
            for (var cur = parent; cur is not null; cur = cur.Parent)
                _pending.Add(cur);
            for (int i = _pending.Count - 1; i >= 0; i--)
                Push(_pending[i]);
        }
        finally
        {
            _pending.Clear();
        }
    }

    /// <summary>
    /// 将过滤器的祖先栈增量同步到 <paramref name="element"/> 的父元素（即其所有严格祖先）：
    /// <list type="bullet">
    /// <item>与上一元素同父（兄弟节点）：0 次操作。</item>
    /// <item>深入子级：1 次 <see cref="Push"/>。</item>
    /// <item>回退一层：1 次 <see cref="Pop()"/>。</item>
    /// <item>任意跨分支跳转：按最小公共祖先（LCA）增量出栈/入栈，O(深度) 且零堆分配。</item>
    /// </list>
    /// </summary>
    public void SyncToParentOf(StyleElement element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        var targetParent = element.Parent;
        int count = _stack.Count;

        // 情形 0：根元素（无祖先）
        if (targetParent is null)
        {
            if (count > 0)
            {
                if (count <= 4 && !_hasSaturated && !_hasSaturatedAttr)
                {
                    while (_stack.Count > 0) Pop();
                }
                else
                {
                    Reset();
                }
            }
            return;
        }

        // 情形 1：与上一个元素同父（DFS 兄弟遍历 —— 最常见）
        if (count > 0 && ReferenceEquals(_stack[count - 1], targetParent))
            return;

        // 情形 2：进入直接子级（targetParent 的父节点即当前栈顶）
        if (count > 0 && ReferenceEquals(targetParent.Parent, _stack[count - 1]))
        {
            Push(targetParent);
            return;
        }
        if (count == 0 && targetParent.Parent is null)
        {
            Push(targetParent);
            return;
        }

        // 情形 3：回退 1 层（子树结束返回父级的下一个兄弟）
        if (count >= 2 && ReferenceEquals(_stack[count - 2], targetParent))
        {
            Pop();
            return;
        }

        // 情形 4：多层纯回退（targetParent 已在当前栈中）
        for (int i = count - 3; i >= 0; i--)
        {
            if (ReferenceEquals(_stack[i], targetParent))
            {
                while (_stack.Count > i + 1) Pop();
                return;
            }
        }

        // 情形 5：一般跨分支跳转 —— 收集目标祖先链并按根起公共前缀找 LCA
        _pending.Clear();
        try
        {
            for (var cur = targetParent; cur is not null; cur = cur.Parent)
                _pending.Add(cur);

            int newDepth = _pending.Count;
            int minDepth = count < newDepth ? count : newDepth;
            int lca = 0;
            while (lca < minDepth && ReferenceEquals(_stack[lca], _pending[newDepth - 1 - lca]))
                lca++;

            if (lca == 0)
            {
                Reset();
            }
            else
            {
                while (_stack.Count > lca) Pop();
            }

            for (int i = newDepth - 1 - lca; i >= 0; i--)
                Push(_pending[i]);
        }
        finally
        {
            _pending.Clear();
        }
    }

    /// <summary>测试某个预计算哈希是否可能存在于当前祖先集合中（返回 false 则保证绝不存在）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool MayContain(uint hash)
    {
        uint h1 = hash & SlotMask;
        if ((_bits[(int)(h1 >> 6)] & (1UL << (int)(h1 & 63))) == 0) return false;
        uint h2 = (hash >> SlotBits) & SlotMask;
        return (_bits[(int)(h2 >> 6)] & (1UL << (int)(h2 & 63))) != 0;
    }

    /// <summary>测试选择器的全部无条件祖先哈希是否都可能存在于当前祖先集合中；任一缺失即快速拒绝。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool MayContainAll(in AncestorFilterHashes hashes)
    {
        uint h0 = hashes.H0;
        if (h0 == 0) return true;
        BloomChecks++;
        if (!MayContain(h0)) { BloomRejections++; return false; }
        uint h1 = hashes.H1;
        if (h1 == 0) return true;
        if (!MayContain(h1)) { BloomRejections++; return false; }
        uint h2 = hashes.H2;
        if (h2 == 0) return true;
        if (!MayContain(h2)) { BloomRejections++; return false; }
        uint h3 = hashes.H3;
        if (h3 == 0) return true;
        if (!MayContain(h3)) { BloomRejections++; return false; }
        return true;
    }

    /// <summary>计算元素类型名哈希（按 CSS ASCII 大小写不敏感规则折叠 A–Z，保证非零）。</summary>
    public static uint HashTag(string tag)
    {
        unchecked
        {
            uint h = FnvOffset ^ SaltTag;
            for (int i = 0; i < tag.Length; i++)
            {
                char c = tag[i];
                if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                h = (h ^ c) * FnvPrime;
            }
            return Finalize(h);
        }
    }

    /// <summary>计算元素类名哈希（大小写敏感，保证非零）。</summary>
    public static uint HashClass(string className)
    {
        unchecked
        {
            uint h = FnvOffset ^ SaltClass;
            for (int i = 0; i < className.Length; i++)
                h = (h ^ className[i]) * FnvPrime;
            return Finalize(h);
        }
    }

    /// <summary>计算元素 ID 哈希（大小写敏感，保证非零）。</summary>
    public static uint HashId(string id)
    {
        unchecked
        {
            uint h = FnvOffset ^ SaltId;
            for (int i = 0; i < id.Length; i++)
                h = (h ^ id[i]) * FnvPrime;
            return Finalize(h);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint Finalize(uint h)
    {
        unchecked
        {
            h ^= h >> 16;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return h == 0 ? 1u : h;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    uint CachedTagHash(string tag)
    {
        var table = _tagHashCache ??= new TagHashSlot[TagHashCacheSize];
        ref var slot = ref table[RuntimeHelpers.GetHashCode(tag) & (TagHashCacheSize - 1)];
        if (ReferenceEquals(slot.Key, tag)) return slot.Hash;
        uint h = HashTag(tag);
        slot.Key = tag;
        slot.Hash = h;
        return h;
    }

    void AddStableClasses(string[] clsArr)
    {
        if (clsArr.Length == 0) return;
        var table = _classHashCache ??= new ClassHashSlot[ClassHashCacheSize];
        ref var slot = ref table[RuntimeHelpers.GetHashCode(clsArr) & (ClassHashCacheSize - 1)];
        if (ReferenceEquals(slot.Key, clsArr))
        {
            if (slot.Many is { } many)
            {
                for (int i = 0; i < many.Length; i++) AddHash(many[i]);
            }
            else if (slot.Single != 0)
            {
                AddHash(slot.Single);
            }
            return;
        }
        if (clsArr.Length == 1)
        {
            uint h = clsArr[0] is { Length: > 0 } c ? HashClass(c) : 0;
            slot.Key = clsArr;
            slot.Single = h;
            slot.Many = null;
            if (h != 0) AddHash(h);
            return;
        }
        int count = 0;
        for (int i = 0; i < clsArr.Length; i++)
            if (clsArr[i] is { Length: > 0 }) count++;
        if (count == 0)
        {
            slot.Key = clsArr;
            slot.Single = 0;
            slot.Many = null;
            return;
        }
        if (count == 1)
        {
            uint h = 0;
            for (int i = 0; i < clsArr.Length; i++)
                if (clsArr[i] is { Length: > 0 } c) { h = HashClass(c); break; }
            slot.Key = clsArr;
            slot.Single = h;
            slot.Many = null;
            AddHash(h);
            return;
        }
        var hashes = new uint[count];
        int p = 0;
        for (int i = 0; i < clsArr.Length; i++)
        {
            if (clsArr[i] is { Length: > 0 } c)
            {
                uint h = HashClass(c);
                hashes[p++] = h;
                AddHash(h);
            }
        }
        slot.Key = clsArr;
        slot.Single = 0;
        slot.Many = hashes;
    }

    void AddElement(StyleElement element)
    {
        if (element.Tag is { Length: > 0 } tag) AddHash(CachedTagHash(tag));
        if (element.Id is { Length: > 0 } id) AddHash(HashId(id));
        var classes = element.Classes;
        if (classes is string[] stableArr && element.HasStableClasses)
        {
            AddStableClasses(stableArr);
        }
        else if (classes is List<string> clsList)
        {
            var span = CollectionsMarshal.AsSpan(clsList);
            for (int i = 0; i < span.Length; i++)
                if (span[i] is { Length: > 0 } c) AddHash(HashClass(c));
        }
        else if (classes is string[] clsArr)
        {
            for (int i = 0; i < clsArr.Length; i++)
                if (clsArr[i] is { Length: > 0 } c) AddHash(HashClass(c));
        }
        else
        {
            int count = classes.Count;
            for (int i = 0; i < count; i++)
                if (classes[i] is { Length: > 0 } c) AddHash(HashClass(c));
        }
    }

    void RemoveElement(StyleElement element)
    {
        if (element.Tag is { Length: > 0 } tag) RemoveHash(HashTag(tag));
        if (element.Id is { Length: > 0 } id) RemoveHash(HashId(id));
        var classes = element.Classes;
        int count = classes.Count;
        for (int i = 0; i < count; i++)
        {
            if (classes[i] is { Length: > 0 } c) RemoveHash(HashClass(c));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void AddHash(uint hash)
    {
        _dirty = true;
        _pushedHashes.Add(hash);
        IncrementSlot(hash & SlotMask);
        IncrementSlot((hash >> SlotBits) & SlotMask);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void RemoveHash(uint hash)
    {
        DecrementSlot(hash & SlotMask);
        DecrementSlot((hash >> SlotBits) & SlotMask);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void IncrementSlot(uint slot)
    {
        byte c = _counts[slot];
        if (c == 0)
        {
            _counts[slot] = 1;
            _bits[(int)(slot >> 6)] |= 1UL << (int)(slot & 63);
        }
        else if (c < byte.MaxValue)
        {
            _counts[slot] = (byte)(c + 1);
            if (c == byte.MaxValue - 1) _hasSaturated = true;
        }
        // 已饱和于 255：保持粘性置位直至 Reset() 或栈清空，绝不回绕为 0
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void DecrementSlot(uint slot)
    {
        byte c = _counts[slot];
        if (c == byte.MaxValue) return; // 饱和槽位保守保留，防止出栈产生假阴性
        if (c > 1)
        {
            _counts[slot] = (byte)(c - 1);
        }
        else if (c == 1)
        {
            _counts[slot] = 0;
            _bits[(int)(slot >> 6)] &= ~(1UL << (int)(slot & 63));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void AddAttrMask(ulong mask)
    {
        if (mask == 0) return;
        _dirty = true;
        if (mask == ulong.MaxValue)
        {
            _unknownAttrDepth++;
            return;
        }
        while (mask != 0)
        {
            int bit = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            byte c = _attrCounts[bit];
            if (c == 0)
            {
                _attrCounts[bit] = 1;
                _attrBits |= 1UL << bit;
            }
            else if (c < byte.MaxValue)
            {
                _attrCounts[bit] = (byte)(c + 1);
                if (c == byte.MaxValue - 1) _hasSaturatedAttr = true;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void RemoveAttrMask(ulong mask)
    {
        if (mask == 0) return;
        if (mask == ulong.MaxValue)
        {
            if (_unknownAttrDepth > 0) _unknownAttrDepth--;
            return;
        }
        while (mask != 0)
        {
            int bit = BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            byte c = _attrCounts[bit];
            if (c == byte.MaxValue) continue;
            if (c > 1) _attrCounts[bit] = (byte)(c - 1);
            else if (c == 1)
            {
                _attrCounts[bit] = 0;
                _attrBits &= ~(1UL << bit);
            }
        }
    }

    void ClearBuffers()
    {
        Array.Clear(_counts, 0, SlotCount);
        Array.Clear(_bits, 0, WordCount);
        Array.Clear(_attrCounts, 0, 64);
        _attrBits = 0;
        _unknownAttrDepth = 0;
        _dirty = false;
        _hasSaturated = false;
        _hasSaturatedAttr = false;
    }
}
