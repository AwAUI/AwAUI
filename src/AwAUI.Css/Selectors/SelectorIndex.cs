using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Selectors;

/// <summary>零开销值类型候选过滤器（供 <see cref="SelectorIndex{T}"/> 在匹配选择器之前内联剪枝，如跳过不成立的 @media 规则）。</summary>
internal interface IEntryFilter<in T>
{
    bool Accept(T value);
}

internal readonly struct AcceptAllFilter<T> : IEntryFilter<T>
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Accept(T value) => true;
}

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
        internal Entry(ComplexSelector selector, T value, int order, PseudoStates requiredStates, PseudoElementKind targetPseudo,
            bool exactBucketMatch, bool requiresRoot, bool requiresNonClassAttr,
            sbyte requiredAttrBitIndex = -1, sbyte requiredAncestorAttrBitIndex = -1)
        {
            Selector = selector;
            Value = value;
            Order = order;
            AncestorHashes = selector.AncestorHashes;
            RequiredStates = requiredStates;
            TargetPseudo = targetPseudo;
            ExactBucketMatch = exactBucketMatch;
            RequiresRoot = requiresRoot;
            RequiresNonClassAttr = requiresNonClassAttr;
            RequiredAttrBitIndex = requiredAttrBitIndex;
            RequiredAncestorAttrBitIndex = requiredAncestorAttrBitIndex;
            ContainsHas = selector.ContainsHas;
            NeedsElementChecks = requiresRoot || requiresNonClassAttr || requiredAttrBitIndex >= 0 || requiredAncestorAttrBitIndex >= 0;
        }

        public ComplexSelector Selector { get; }

        public T Value { get; }

        /// <summary>加入索引的顺序（即出现顺序）。</summary>
        public int Order { get; }

        public Specificity Specificity => Selector.Specificity;

        /// <summary>内联缓存的无条件祖先哈希，匹配热路径避免再次解引用 <see cref="Selector"/>。</summary>
        internal readonly AncestorFilterHashes AncestorHashes;

        /// <summary>主体复合选择器直接要求的元素状态位掩码（如 :hover / :focus / :disabled），匹配前单指令拒绝。</summary>
        internal readonly PseudoStates RequiredStates;

        /// <summary>选择器目标伪元素（::part() 映射为 None，与 <see cref="SelectorMatcher"/> 一致）。</summary>
        internal readonly PseudoElementKind TargetPseudo;

        /// <summary>
        /// 为 true 时表示整个选择器仅由所在桶键本身 + <see cref="RequiredStates"/> + <see cref="TargetPseudo"/> 组成（无组合器及其他简单选择器），
        /// 命中桶且状态与伪元素满足后可直接判定匹配，完全跳过 <see cref="SelectorMatcher.Matches"/>。
        /// </summary>
        internal readonly bool ExactBucketMatch;

        /// <summary>内联缓存的 <see cref="ComplexSelector.ContainsHas"/>。</summary>
        internal readonly bool ContainsHas;

        // 普通类/标签规则不需要逐项检查根、属性和祖先指纹。
        internal readonly bool NeedsElementChecks;

        /// <summary>主体要求 <c>:root</c>：非根元素单指令拒绝。</summary>
        internal readonly bool RequiresRoot;

        /// <summary>主体要求非 <c>class</c> 的属性选择器（如 <c>[hidden]</c>、<c>[data-*]</c>）：普通无属性元素单指令拒绝。</summary>
        internal readonly bool RequiresNonClassAttr;

        /// <summary>主体直接要求的某个 ASCII 属性名在 <see cref="StyleElement.AttributeNameFilter"/> 中的位号（<c>-1</c> 表示无）。</summary>
        internal readonly sbyte RequiredAttrBitIndex;

        /// <summary>严格祖先无条件要求的某个 ASCII 属性名在 <see cref="StyleElement.AttributeNameFilter"/> 中的位号（<c>-1</c> 表示无）。</summary>
        internal readonly sbyte RequiredAncestorAttrBitIndex;
    }

    enum BucketKind { Id, Class, Tag, Part, ParentClass, Attribute, Universal }

    /// <summary>
    /// 主体没有 id / class / 类型键、但要求某个属性的选择器（<c>[data-slot=card]</c>、<c>[part=item]:hover</c>、<c>:is([x=a], [x=b])</c>）按属性名分组：
    /// 每个元素对每个属性名只读一次属性，再按值取候选，不必逐条检查。组件库的规则大多是这种形式，原先全部落入通配桶。
    /// </summary>
    sealed class AttributeBucket
    {
        public readonly string Name;
        /// <summary>要求属性存在、但值不能直接索引的选择器（<c>[hidden]</c>、<c>[x^=a]</c>）。</summary>
        public readonly List<Entry> Any = new();
        /// <summary>要求属性等于某个值的选择器。键按大小写不敏感比较（选择器可带 i 标志），精确比较由匹配器完成。</summary>
        public readonly Dictionary<string, List<Entry>> Values = new(AsciiCase.Comparer);
        /// <summary>属性名在 <see cref="StyleElement.AttributeNameFilter"/> 中的位：元素的指纹不含它时整个桶跳过。</summary>
        public readonly ulong NameBit;
        public bool HasSharingBreaker;
        public Entry[]? FrozenAny;
        public BucketMap? FrozenValues;

        public AttributeBucket(string name)
        {
            Name = name;
            NameBit = StyleElement.AttributeNameBit(name);
        }

        public void Freeze()
        {
            FrozenAny = Any.Count > 0 ? Any.ToArray() : Array.Empty<Entry>();
            FrozenValues = Values.Count > 0 ? new BucketMap(Values, foldAscii: true) : null;
        }

        public void Unfreeze()
        {
            FrozenAny = null;
            FrozenValues = null;
        }
    }

    static readonly Comparison<Entry> ByOrderComparison = (a, b) => a.Order.CompareTo(b.Order);

    // 冻结后只做 string → Entry[] 查询。采样散列只负责选槽，不能代替完整的键比较。
    // 常见的短 class 名只采样首、中、尾字符；大量相似键拥挤时切换到完整散列，限制探测成本。
    sealed class BucketMap
    {
        const int ProbeLimit = 6;
        readonly record struct Slot(string Key, Entry[] Values);
        readonly Slot[] _slots;
        Dictionary<string, Entry[]>? _overflow;
        readonly int _fold;
        int _minLength, _lengthRange;
        // 仅作否定过滤，首字符的低 6 位冲突只会多查一次表。
        // 存缺失位，使热更新前已冻结的实例（字段默认 0）仍可正常查询。
        ulong _missingInitials;

        public BucketMap(Dictionary<string, List<Entry>> source, bool foldAscii = false)
        {
            _fold = foldAscii ? 32 : 0;
            var slots = new Slot[BitOperations.RoundUpToPowerOf2((uint)source.Count * 2)];
            ulong initials = 0;
            int min = int.MaxValue, max = 0;
            foreach (var (key, list) in source)
            {
                if (key.Length != 0) initials |= 1UL << (key[0] | _fold);
                min = Math.Min(min, key.Length);
                max = Math.Max(max, key.Length);
                int index = Hash(key) & (slots.Length - 1);
                int probes = 0;
                while (slots[index].Key is not null && ++probes < ProbeLimit)
                    index = (index + 1) & (slots.Length - 1);
                if (probes == ProbeLimit)
                    (_overflow ??= new(source.Comparer)).Add(key, list.ToArray());
                else
                    slots[index] = new(key, list.ToArray());
            }
            _slots = slots;
            _missingInitials = ~initials;
            _minLength = min;
            _lengthRange = max - min;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        int Hash(string key)
        {
            int n = key.Length;
            if (n == 0) return 0;
            int h = (key[0] | _fold) * 31 + n;
            h = h * 31 + (key[n >> 1] | _fold);
            if (n > 4) h = h * 31 + (key[n - 2] | _fold);
            h = h * 31 + (key[n - 1] | _fold);
            return (int)((uint)h * 2654435761u >> 8);
        }

        // 仅普通 class 桶使用。原槽即使空了也不能删键（会截断探测链）；新增键放入
        // overflow，最后一次撤回即删除，避免动态尺寸类使表随编辑历史无限增长。
        public void ReplaceClass(string key, Entry[] values)
        {
            int index = Hash(key) & (_slots.Length - 1);
            for (int i = 0; i < ProbeLimit; i++)
            {
                if (_slots[index].Key is null) break;
                if (_slots[index].Key == key)
                {
                    _slots[index] = new(key, values);
                    return;
                }
                index = (index + 1) & (_slots.Length - 1);
            }
            if (values.Length == 0)
            {
                _overflow?.Remove(key);
                return;
            }
            (_overflow ??= new(StringComparer.Ordinal))[key] = values;
            // 否定过滤只能放宽，不能把新增键挡在查表之前。
            int max = Math.Max(_minLength + _lengthRange, key.Length);
            _minLength = Math.Min(_minLength, key.Length);
            _lengthRange = max - _minLength;
            if (key.Length > 0) _missingInitials &= ~(1UL << key[0]);
        }

        public bool TryGetValue(string key, out Entry[] values)
        {
            ArgumentNullException.ThrowIfNull(key);
            if ((uint)(key.Length - _minLength) <= (uint)_lengthRange
                && (key.Length == 0 || (_missingInitials & (1UL << (key[0] | _fold))) == 0))
            {
                var slots = _slots;
                int index = Hash(key) & (slots.Length - 1);
                for (int i = 0; i < ProbeLimit; i++)
                {
                    ref readonly var slot = ref slots[index];
                    if (slot.Key is null) break;
                    if (_fold == 0 ? key == slot.Key : AsciiCase.EqualsIgnoreCase(key, slot.Key))
                    {
                        values = slot.Values;
                        return true;
                    }
                    index = (index + 1) & (slots.Length - 1);
                }
                if (_overflow is not null) return _overflow.TryGetValue(key, out values!);
            }
            values = null!;
            return false;
        }
    }

    /// <summary>一组桶（支持写入期动态构桶，以及 <see cref="Freeze"/> 后的只读索引与平铺数组快路径）。</summary>
    sealed class Buckets
    {
        public readonly Dictionary<string, List<Entry>> Ids = new(StringComparer.Ordinal);
        public readonly Dictionary<string, List<Entry>> Classes = new(StringComparer.Ordinal);
        public readonly Dictionary<string, List<Entry>> Tags = new(AsciiCase.Comparer);
        public readonly Dictionary<string, List<Entry>> Parts = new(StringComparer.Ordinal);
        public readonly Dictionary<string, List<Entry>> ParentClasses = new(StringComparer.Ordinal);
        public readonly List<Entry> Universal = new();
        public readonly List<AttributeBucket> Attributes = new();

        /// <summary><paramref name="values"/> 为 null 时按「属性存在」索引，否则在每个值下各登记一次（同一元素只有一个值，不会重复命中）。</summary>
        public void AddAttribute(string name, List<string>? values, Entry entry, bool isSharingBreaker)
        {
            if (_frozen) Unfreeze();
            AttributeBucket? bucket = null;
            foreach (var b in Attributes)
                if (string.Equals(b.Name, name, StringComparison.Ordinal)) { bucket = b; break; }
            if (bucket is null) Attributes.Add(bucket = new AttributeBucket(name));
            if (isSharingBreaker)
            {
                bucket.HasSharingBreaker = true;
                _attributeBreakerBits |= bucket.NameBit;
            }
            if (values is null) { bucket.Any.Add(entry); return; }
            foreach (var v in values) AddTo(bucket.Values, v, entry);
        }

        // 预匹配样式共享安全性元数据（按桶记录含兄弟组合器 / 结构伪类 / :has() / 非状态伪类的规则）
        HashSet<string>? _classBreakers;
        HashSet<string>? _tagBreakers;
        HashSet<string>? _parentClassBreakers;
        AttributeBucket[]? _frozenAttributeBreakers;
        ulong _attributeBreakerBits;
        bool _universalBreaker;
        ulong _universalParentBreakerBits;

        // 按 class 数组实例缓存合并后的候选（见 StyleElement.HasStableClasses）：同一份多 class 文本的元素共用一个数组实例，
        // 每个元素只需一次按引用的查找，不再逐个 class 查字典。128 组 × 4 路组相联减少冲突；单 class 直接查冻结索引，不分配缓存表。
        const int ClassCacheSets = 128;
        const int ClassCacheWays = 4;
        const int ClassCacheSize = ClassCacheSets * ClassCacheWays;
        struct ClassCacheSlot
        {
            public string[]? Key;
            public Entry[]? Candidates;
        }
        ClassCacheSlot[]? _classCache;
        ClassCacheSlot[]? _parentClassCache;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Entry[] CachedCandidates(ref ClassCacheSlot[]? cache, BucketMap map, string[] classes)
        {
            var table = cache ??= new ClassCacheSlot[ClassCacheSize];
            int start = (RuntimeHelpers.GetHashCode(classes) & (ClassCacheSets - 1)) * ClassCacheWays;
            for (int i = 0; i < ClassCacheWays; i++)
            {
                ref var slot = ref table[start + i];
                if (ReferenceEquals(slot.Key, classes)) return slot.Candidates!;
                if (slot.Key is null) break;
            }
            return BuildCandidates(table, start, map, classes);
        }

        static Entry[] BuildCandidates(ClassCacheSlot[] table, int start, BucketMap map, string[] classes)
        {
            Entry[]? single = null;
            int buckets = 0;
            int total = 0;
            for (int i = 0; i < classes.Length; i++)
            {
                // 稳定的 class 数组约定无重复；这里仍然查重，保证同一个桶不会合并两次
                if (!map.TryGetValue(classes[i], out var bucket) || bucket.Length == 0 || (i > 0 && IsDuplicateSpan(classes, i))) continue;
                single = bucket;
                buckets++;
                total += bucket.Length;
            }
            Entry[] result;
            if (buckets == 0) result = Array.Empty<Entry>();
            else if (buckets == 1) result = single!;
            else
            {
                result = new Entry[total];
                int pos = 0;
                for (int i = 0; i < classes.Length; i++)
                {
                    if (!map.TryGetValue(classes[i], out var bucket) || bucket.Length == 0 || (i > 0 && IsDuplicateSpan(classes, i))) continue;
                    Array.Copy(bucket, 0, result, pos, bucket.Length);
                    pos += bucket.Length;
                }
            }
            for (int i = start + ClassCacheWays - 1; i > start; i--) table[i] = table[i - 1];
            table[start].Key = classes;
            table[start].Candidates = result;
            return result;
        }

        const int BreakerCacheSize = 128;
        struct BreakerCacheSlot
        {
            public string[]? Key;
            public bool Hit;
        }
        BreakerCacheSlot[]? _classBreakerCache;
        BreakerCacheSlot[]? _parentClassBreakerCache;

        BucketMap? _frozenIds;
        BucketMap? _frozenClasses;
        BucketMap? _frozenTags;
        BucketMap? _frozenParts;
        BucketMap? _frozenParentClasses;
        Entry[]? _frozenUniversal;
        AttributeBucket[]? _frozenAttributes;
        ulong _allAttributeBits;
        bool _frozen;

        public void RefreshClass(string key)
        {
            if (!_frozen) return;
            _classCache = null;
            if (_frozenClasses is null) _frozenClasses = new BucketMap(Classes);
            else _frozenClasses.ReplaceClass(key, Classes.TryGetValue(key, out var list) ? list.ToArray() : []);
        }

        void Unfreeze()
        {
            _frozen = false;
            _frozenIds = _frozenClasses = _frozenTags = _frozenParts = _frozenParentClasses = null;
            _frozenUniversal = null;
            _frozenAttributes = null;
            _allAttributeBits = 0;
            foreach (var b in Attributes) b.Unfreeze();
            _frozenAttributeBreakers = null;
            _classCache = _parentClassCache = null;
            _classBreakerCache = _parentClassBreakerCache = null;
        }

        public void Add(BucketKind kind, string? key, Entry entry, bool isSharingBreaker, ulong directParentAttrBit = 0)
        {
            if (_frozen) Unfreeze();
            switch (kind)
            {
                case BucketKind.Id: AddTo(Ids, key!, entry); break;
                case BucketKind.Class:
                    AddTo(Classes, key!, entry);
                    if (isSharingBreaker) (_classBreakers ??= new HashSet<string>(StringComparer.Ordinal)).Add(key!);
                    break;
                case BucketKind.Tag:
                    AddTo(Tags, key!, entry);
                    if (isSharingBreaker) (_tagBreakers ??= new HashSet<string>(AsciiCase.Comparer)).Add(key!);
                    break;
                case BucketKind.Part: AddTo(Parts, key!, entry); break;
                case BucketKind.ParentClass:
                    AddTo(ParentClasses, key!, entry);
                    if (isSharingBreaker) (_parentClassBreakers ??= new HashSet<string>(StringComparer.Ordinal)).Add(key!);
                    break;
                default:
                    Universal.Add(entry);
                    if (isSharingBreaker)
                    {
                        // 只可能命中「直系父元素带某 ASCII 属性」的元素：按父级属性指纹局部阻断，不再全局关闭样式共享
                        if (directParentAttrBit != 0) _universalParentBreakerBits |= directParentAttrBit;
                        else _universalBreaker = true;
                    }
                    break;
            }
        }

        public void Freeze()
        {
            if (_frozen) return;
            _frozenIds = Ids.Count > 0 ? new BucketMap(Ids) : null;
            _frozenClasses = Classes.Count > 0 ? new BucketMap(Classes) : null;
            _frozenTags = Tags.Count > 0 ? new BucketMap(Tags, foldAscii: true) : null;
            _frozenParts = Parts.Count > 0 ? new BucketMap(Parts) : null;
            _frozenParentClasses = ParentClasses.Count > 0 ? new BucketMap(ParentClasses) : null;
            _frozenUniversal = Universal.Count > 0 ? Universal.ToArray() : Array.Empty<Entry>();
            if (Attributes.Count > 0)
            {
                var attrs = Attributes.ToArray();
                ulong mask = 0;
                for (int i = 0; i < attrs.Length; i++)
                {
                    attrs[i].Freeze();
                    mask |= attrs[i].NameBit;
                }
                _frozenAttributes = attrs;
                _allAttributeBits = mask;
            }
            else
            {
                _frozenAttributes = null;
                _allAttributeBits = 0;
            }
            if (_attributeBreakerBits != 0)
            {
                var ab = new List<AttributeBucket>();
                foreach (var b in Attributes)
                    if (b.HasSharingBreaker) ab.Add(b);
                _frozenAttributeBreakers = ab.Count > 0 ? ab.ToArray() : null;
            }
            else _frozenAttributeBreakers = null;
            _frozen = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool CanShareStyle(StyleElement element)
        {
            if (_universalBreaker) return false;
            if (_universalParentBreakerBits != 0 && element.Parent is { } breakerParent
                && (breakerParent.AttributeNameFilter & _universalParentBreakerBits) != 0) return false;
            if (_frozen)
            {
                if (_tagBreakers is not null && _tagBreakers.Contains(element.Tag)) return false;
                if (_classBreakers is not null && HasAnyBreakerCached(_classBreakers, element, ref _classBreakerCache)) return false;
                if (_parentClassBreakers is not null && element.Parent is { } parent && HasAnyBreakerCached(_parentClassBreakers, parent, ref _parentClassBreakerCache)) return false;
                if (_frozenAttributeBreakers is not null && !element.IsPlainForStyleSharing && (element.AttributeNameFilter & _attributeBreakerBits) != 0)
                {
                    ulong filter = element.AttributeNameFilter;
                    var breakers = _frozenAttributeBreakers;
                    for (int i = 0; i < breakers.Length; i++)
                    {
                        var b = breakers[i];
                        if ((filter & b.NameBit) != 0 && element.GetAttribute(b.Name) is not null) return false;
                    }
                }
                return true;
            }
            if (_tagBreakers is not null && _tagBreakers.Contains(element.Tag)) return false;
            if (_classBreakers is not null && HasAnyBreaker(_classBreakers, element.Classes)) return false;
            if (_parentClassBreakers is not null && element.Parent is { } parent2 && HasAnyBreaker(_parentClassBreakers, parent2.Classes)) return false;
            if (_attributeBreakerBits != 0 && !element.IsPlainForStyleSharing && (element.AttributeNameFilter & _attributeBreakerBits) != 0)
            {
                ulong filter = element.AttributeNameFilter;
                for (int i = 0; i < Attributes.Count; i++)
                {
                    var b = Attributes[i];
                    if (b.HasSharingBreaker && (filter & b.NameBit) != 0 && element.GetAttribute(b.Name) is not null) return false;
                }
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool HasAnyBreakerCached(HashSet<string> breakers, StyleElement element, ref BreakerCacheSlot[]? cache)
        {
            var classes = element.Classes;
            if (classes is string[] arr && element.HasStableClasses)
            {
                if (arr.Length == 0) return false;
                if (arr.Length == 1) return breakers.Contains(arr[0]);
                var table = cache ??= new BreakerCacheSlot[BreakerCacheSize];
                ref var slot = ref table[RuntimeHelpers.GetHashCode(arr) & (BreakerCacheSize - 1)];
                if (ReferenceEquals(slot.Key, arr)) return slot.Hit;
                bool hit = false;
                for (int i = 0; i < arr.Length; i++)
                    if (breakers.Contains(arr[i])) { hit = true; break; }
                slot.Key = arr;
                slot.Hit = hit;
                return hit;
            }
            return HasAnyBreaker(breakers, classes);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool HasAnyBreaker(HashSet<string> breakers, IReadOnlyList<string> classes)
        {
            if (classes is string[] arr)
            {
                for (int i = 0; i < arr.Length; i++)
                    if (breakers.Contains(arr[i])) return true;
                return false;
            }
            int count = classes.Count;
            for (int i = 0; i < count; i++)
                if (breakers.Contains(classes[i])) return true;
            return false;
        }

        /// <summary>追加元素可能命中的候选（未排序）。</summary>
        public void Collect(StyleElement element, List<Entry> result)
        {
            if (_frozen)
            {
                if (_frozenIds is not null && element.Id is { } id && _frozenIds.TryGetValue(id, out var byId))
                    result.AddRange(byId);
                if (_frozenClasses is not null)
                {
                    var classes = element.Classes;
                    int clsCount = classes.Count;
                    for (int i = 0; i < clsCount; i++)
                    {
                        var c = classes[i];
                        if (_frozenClasses.TryGetValue(c, out var byClass) && (i == 0 || !IsDuplicate(classes, i)))
                            result.AddRange(byClass);
                    }
                }
                if (_frozenTags is not null && _frozenTags.TryGetValue(element.Tag, out var byTag))
                    result.AddRange(byTag);
                if (_frozenParts is not null)
                {
                    var parts = element.Parts;
                    int partCount = parts.Count;
                    for (int i = 0; i < partCount; i++)
                    {
                        if (_frozenParts.TryGetValue(parts[i], out var byPart) && (i == 0 || !IsDuplicate(parts, i)))
                            result.AddRange(byPart);
                    }
                }
                if (_frozenParentClasses is not null && element.Parent is { } parentEl)
                {
                    var pClasses = parentEl.Classes;
                    int pCount = pClasses.Count;
                    for (int i = 0; i < pCount; i++)
                    {
                        if (_frozenParentClasses.TryGetValue(pClasses[i], out var byParent) && (i == 0 || !IsDuplicate(pClasses, i)))
                            result.AddRange(byParent);
                    }
                }
                CollectAttributes(element, result);
                if (_frozenUniversal is { Length: > 0 } univ)
                    result.AddRange(univ);
                return;
            }

            if (Ids.Count > 0 && element.Id is { } id2 && Ids.TryGetValue(id2, out var byId2)) result.AddRange(byId2);
            if (Classes.Count > 0)
            {
                var classes = element.Classes;
                int clsCount = classes.Count;
                for (int i = 0; i < clsCount; i++)
                {
                    var c = classes[i];
                    if (Classes.TryGetValue(c, out var byClass) && (i == 0 || !IsDuplicate(classes, i)))
                        result.AddRange(byClass);
                }
            }
            if (Tags.Count > 0 && Tags.TryGetValue(element.Tag, out var byTag2)) result.AddRange(byTag2);
            if (Parts.Count > 0)
            {
                var parts = element.Parts;
                int partCount = parts.Count;
                for (int i = 0; i < partCount; i++)
                {
                    if (Parts.TryGetValue(parts[i], out var byPart) && (i == 0 || !IsDuplicate(parts, i)))
                        result.AddRange(byPart);
                }
            }
            if (ParentClasses.Count > 0 && element.Parent is { } parentEl2)
            {
                var pClasses = parentEl2.Classes;
                int pCount = pClasses.Count;
                for (int i = 0; i < pCount; i++)
                {
                    if (ParentClasses.TryGetValue(pClasses[i], out var byParent) && (i == 0 || !IsDuplicate(pClasses, i)))
                        result.AddRange(byParent);
                }
            }
            CollectAttributes(element, result);
            if (Universal.Count > 0) result.AddRange(Universal);
        }

        void CollectAttributes(StyleElement element, List<Entry> result)
        {
            if (Attributes.Count == 0 || element.IsPlainForStyleSharing) return;
            foreach (var b in Attributes)
            {
                if (element.GetAttribute(b.Name) is not { } value) continue;
                if (b.Any.Count > 0) result.AddRange(b.Any);
                if (b.Values.TryGetValue(value, out var byValue)) result.AddRange(byValue);
            }
        }

        /// <summary>直接按桶遍历并即时过滤匹配项，跳过未匹配候选的复制与排序。</summary>
        public void CollectMatches<TFilter>(StyleElement element, List<Entry> result, PseudoElementKind pseudoElement,
            ref HasMatchCache? hasCache, AncestorBloomFilter? ancestorBloom, ref TFilter filter, out bool evaluatedHas)
            where TFilter : struct, IEntryFilter<T>
        {
            evaluatedHas = false;
            PseudoStates states = element.States;
            bool isRoot = element.IsRoot;
            bool isPlain = element.IsPlainForStyleSharing;
            ulong attrNames = element.AttributeNameFilter;
            ulong ancestorAttrNames = ancestorBloom is not null ? ancestorBloom.AncestorAttributeMask : ulong.MaxValue;
            if (_frozen)
            {
                if (_frozenIds is not null && element.Id is { } id && _frozenIds.TryGetValue(id, out var byId))
                    MatchSpan(byId, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                if (_frozenClasses is not null)
                {
                    var classes = element.Classes;
                    if (classes is List<string> clsList)
                    {
                        var span = CollectionsMarshal.AsSpan(clsList);
                        for (int i = 0; i < span.Length; i++)
                        {
                            var c = span[i];
                            if (_frozenClasses.TryGetValue(c, out var byClass) && (i == 0 || !IsDuplicateSpan(span, i)))
                                MatchSpan(byClass, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                        }
                    }
                    else if (classes is string[] stableArr && (stableArr.Length <= 1 || element.HasStableClasses))
                    {
                        if (stableArr.Length == 1)
                        {
                            if (_frozenClasses.TryGetValue(stableArr[0], out var byClass))
                                MatchSpan(byClass, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                        }
                        else if (stableArr.Length > 1)
                        {
                            var merged = CachedCandidates(ref _classCache, _frozenClasses, stableArr);
                            if (merged.Length != 0)
                                MatchSpan(merged, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                        }
                    }
                    else if (classes is string[] clsArr)
                    {
                        ReadOnlySpan<string> span = clsArr;
                        for (int i = 0; i < span.Length; i++)
                        {
                            var c = span[i];
                            if (_frozenClasses.TryGetValue(c, out var byClass) && (i == 0 || !IsDuplicateSpan(span, i)))
                                MatchSpan(byClass, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                        }
                    }
                    else
                    {
                        int clsCount = classes.Count;
                        for (int i = 0; i < clsCount; i++)
                        {
                            var c = classes[i];
                            if (_frozenClasses.TryGetValue(c, out var byClass) && (i == 0 || !IsDuplicate(classes, i)))
                                MatchSpan(byClass, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                        }
                    }
                }
                if (_frozenTags is not null && _frozenTags.TryGetValue(element.Tag, out var byTag))
                    MatchSpan(byTag, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                if (_frozenParts is not null)
                {
                    var parts = element.Parts;
                    int partCount = parts.Count;
                    for (int i = 0; i < partCount; i++)
                    {
                        if (_frozenParts.TryGetValue(parts[i], out var byPart) && (i == 0 || !IsDuplicate(parts, i)))
                            MatchSpan(byPart, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                    }
                }
                if (_frozenParentClasses is not null && element.Parent is { } parentEl)
                {
                    var pClasses = parentEl.Classes;
                    if (pClasses is string[] pStable && parentEl.HasStableClasses)
                    {
                        if (pStable.Length == 1)
                        {
                            if (_frozenParentClasses.TryGetValue(pStable[0], out var byParent))
                                MatchSpan(byParent, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                        }
                        else if (pStable.Length > 1)
                        {
                            var byParent = CachedCandidates(ref _parentClassCache, _frozenParentClasses, pStable);
                            if (byParent.Length != 0)
                                MatchSpan(byParent, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                        }
                    }
                    else if (pClasses is string[] pArr)
                    {
                        ReadOnlySpan<string> span = pArr;
                        for (int i = 0; i < span.Length; i++)
                        {
                            if (_frozenParentClasses.TryGetValue(span[i], out var byParent) && (i == 0 || !IsDuplicateSpan(span, i)))
                                MatchSpan(byParent, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                        }
                    }
                    else
                    {
                        int pCount = pClasses.Count;
                        for (int i = 0; i < pCount; i++)
                        {
                            if (_frozenParentClasses.TryGetValue(pClasses[i], out var byParent) && (i == 0 || !IsDuplicate(pClasses, i)))
                                MatchSpan(byParent, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                        }
                    }
                }
                if (Attributes.Count > 0 && !isPlain)
                    MatchAttributes(element, states, pseudoElement, isRoot, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                if (_frozenUniversal is { Length: > 0 } univ)
                    MatchSpan(univ, element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                return;
            }

            if (Ids.Count > 0 && element.Id is { } id2 && Ids.TryGetValue(id2, out var byId2))
                MatchSpan(CollectionsMarshal.AsSpan(byId2), element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
            if (Classes.Count > 0)
            {
                var classes = element.Classes;
                int clsCount = classes.Count;
                for (int i = 0; i < clsCount; i++)
                {
                    var c = classes[i];
                    if (Classes.TryGetValue(c, out var byClass) && (i == 0 || !IsDuplicate(classes, i)))
                        MatchSpan(CollectionsMarshal.AsSpan(byClass), element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                }
            }
            if (Tags.Count > 0 && Tags.TryGetValue(element.Tag, out var byTag2))
                MatchSpan(CollectionsMarshal.AsSpan(byTag2), element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
            if (Parts.Count > 0)
            {
                var parts = element.Parts;
                int partCount = parts.Count;
                for (int i = 0; i < partCount; i++)
                {
                    if (Parts.TryGetValue(parts[i], out var byPart) && (i == 0 || !IsDuplicate(parts, i)))
                        MatchSpan(CollectionsMarshal.AsSpan(byPart), element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                }
            }
            if (ParentClasses.Count > 0 && element.Parent is { } parentEl2)
            {
                var pClasses = parentEl2.Classes;
                int pCount = pClasses.Count;
                for (int i = 0; i < pCount; i++)
                {
                    if (ParentClasses.TryGetValue(pClasses[i], out var byParent) && (i == 0 || !IsDuplicate(pClasses, i)))
                        MatchSpan(CollectionsMarshal.AsSpan(byParent), element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                }
            }
            if (Attributes.Count > 0 && !isPlain)
                MatchAttributes(element, states, pseudoElement, isRoot, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
            if (Universal.Count > 0)
                MatchSpan(CollectionsMarshal.AsSpan(Universal), element, states, pseudoElement, isRoot, isPlain, attrNames, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
        }

        void MatchAttributes<TFilter>(StyleElement element, PseudoStates states, PseudoElementKind pseudoElement, bool isRoot,
            ulong names, ulong ancestorAttrNames, List<Entry> result,
            ref HasMatchCache? hasCache, AncestorBloomFilter? ancestorBloom, ref TFilter filter, ref bool evaluatedHas)
            where TFilter : struct, IEntryFilter<T>
        {
            if (_frozenAttributes is { } frozen)
            {
                if ((names & _allAttributeBits) == 0) return;
                for (int i = 0; i < frozen.Length; i++)
                {
                    var b = frozen[i];
                    if ((names & b.NameBit) == 0) continue;
                    if (element.GetAttribute(b.Name) is not { } value) continue;
                    if (b.FrozenAny!.Length > 0)
                        MatchSpan(b.FrozenAny, element, states, pseudoElement, isRoot, false, names, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                    if (b.FrozenValues is not null && b.FrozenValues.TryGetValue(value, out var byValue))
                        MatchSpan(byValue, element, states, pseudoElement, isRoot, false, names, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                }
                return;
            }
            foreach (var b in CollectionsMarshal.AsSpan(Attributes))
            {
                if ((names & b.NameBit) == 0) continue;
                if (element.GetAttribute(b.Name) is not { } value) continue;
                if (b.Any.Count > 0)
                    MatchSpan(CollectionsMarshal.AsSpan(b.Any), element, states, pseudoElement, isRoot, false, names, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
                if (b.Values.Count > 0 && b.Values.TryGetValue(value, out var byValue))
                    MatchSpan(CollectionsMarshal.AsSpan(byValue), element, states, pseudoElement, isRoot, false, names, ancestorAttrNames, result, ref hasCache, ancestorBloom, ref filter, ref evaluatedHas);
            }
        }

        // 同一个匹配循环供多种桶共用；内联会让 NativeAOT 在每个调用点复制整段过滤和匹配逻辑。
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void MatchSpan<TFilter>(ReadOnlySpan<Entry> entries, StyleElement element, PseudoStates states, PseudoElementKind pseudoElement,
            bool isRoot, bool isPlain, ulong attrNames, ulong ancestorAttrNames, List<Entry> result,
            ref HasMatchCache? hasCache, AncestorBloomFilter? ancestorBloom, ref TFilter filter, ref bool evaluatedHas)
            where TFilter : struct, IEntryFilter<T>
        {
            for (int i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                // 先做只读索引项自身的检查，过滤器（解引用规则）放在其后
                if ((states & e.RequiredStates) != e.RequiredStates) continue;
                if (e.TargetPseudo != pseudoElement) continue;
                if (e.NeedsElementChecks)
                {
                    if (e.RequiresRoot && !isRoot) continue;
                    if (e.RequiresNonClassAttr && isPlain) continue;
                    if (e.RequiredAttrBitIndex >= 0 && ((attrNames >> e.RequiredAttrBitIndex) & 1UL) == 0) continue;
                    if (e.RequiredAncestorAttrBitIndex >= 0 && ((ancestorAttrNames >> e.RequiredAncestorAttrBitIndex) & 1UL) == 0) continue;
                }
                if (!filter.Accept(e.Value)) continue;
                if (e.ExactBucketMatch)
                {
                    result.Add(e);
                    continue;
                }
                if (ancestorBloom is not null && e.AncestorHashes.H0 != 0 && !ancestorBloom.MayContainAll(in e.AncestorHashes))
                    continue;
                if (e.ContainsHas) hasCache ??= new HasMatchCache(); // 这次收集内的候选共享一个访问预算
                bool matched = SelectorMatcher.MatchesIndexed(e.Selector, element, hasCache, out bool hasEval);
                if (hasEval) evaluatedHas = true;
                if (matched) result.Add(e);
            }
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

    /// <summary>冻结所有桶为只读索引与平铺数组，加速后续大量查询。</summary>
    internal void Freeze()
    {
        _normal.Freeze();
        _pseudo.Freeze();
    }

    /// <summary>检查普通元素（无 ID / 属性 / 部件 / 非根）所在候选桶是否不含破坏预匹配样式共享的规则。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool CanShareStyle(StyleElement element) => _normal.CanShareStyle(element);

    // 仅级联引擎验证过的单一 .class 选择器：不带状态、祖先、伪元素和共享阻断特征。
    // 跨规则顺序由 CompiledRule.Order 给出，Entry.Order 只在同一规则内部使用。
    internal void AddSimpleClass(ComplexSelector selector, T value)
    {
        var key = ((ClassSelector)selector.Subject.SimpleItems[0]).Name;
        AddTo(_normal.Classes, key, new Entry(selector, value, Count++, default, default, true, false, false));
        _normal.RefreshClass(key);
    }

    internal void RemoveSimpleClass(ComplexSelector selector, T value)
    {
        var key = ((ClassSelector)selector.Subject.SimpleItems[0]).Name;
        var list = _normal.Classes[key];
        for (int i = 0; i < list.Count; i++)
        {
            if (!ReferenceEquals(list[i].Value, value)) continue;
            list.RemoveAt(i);
            if (list.Count == 0) _normal.Classes.Remove(key);
            Count--;
            _normal.RefreshClass(key);
            return;
        }
        throw new InvalidOperationException("Missing indexed class rule.");
    }

    /// <summary>加入一个选择器。</summary>
    public Entry Add(ComplexSelector selector, T value)
    {
        if (selector is null) throw new ArgumentNullException(nameof(selector));
        var (kind, key) = KeyOf(selector);
        var pe = selector.PseudoElement?.PseudoElement ?? PseudoElementKind.None;
        var targetPseudo = pe == PseudoElementKind.Part ? PseudoElementKind.None : pe;
        ExtractSubjectFastPath(selector, kind, key, targetPseudo, out var requiredStates, out bool exactBucketMatch, out bool requiresRoot, out bool requiresNonClassAttr);
        ExtractRequiredAttributeBits(selector, out sbyte attrBitIndex, out sbyte ancestorAttrBitIndex, out ulong directParentAttrBit);
        var entry = new Entry(selector, value, Count++, requiredStates, targetPseudo, exactBucketMatch, requiresRoot, requiresNonClassAttr, attrBitIndex, ancestorAttrBitIndex);
        if (entry.AncestorHashes.H0 != 0 || ancestorAttrBitIndex >= 0) HasAncestorHashes = true;
        bool targetsPseudo = TargetsPseudoElement(selector);
        bool breaker = !targetsPseudo && IsSharingBreaker(selector);
        var buckets = targetsPseudo ? _pseudo : _normal;
        // 组件库常写 div[data-slot="x"]：留在标签桶里时，每个带属性的 div 都要逐条试匹配全部组件的规则。等值属性的区分度远高于标签，
        // 有它时改按属性值分桶；属性桶按属性名位图记录共享破坏者，只阻断带有对应属性的元素，不影响无属性元素的样式共享。
        if ((kind == BucketKind.Universal || kind == BucketKind.Tag)
            && AttributeKeyOf(selector.Subject, out var attribute, out var values)
            && (kind == BucketKind.Universal || values is not null))
            buckets.AddAttribute(attribute!, values, entry, breaker);
        else buckets.Add(kind, key, entry, breaker, directParentAttrBit);
        return entry;
    }

    /// <summary>
    /// 提取主体与严格祖先各自无条件要求的一个 ASCII 属性名位号（<c>-1</c> 表示无或非 ASCII），
    /// 以及通配主体经子组合器相连的直系父级属性位（供局部共享阻断使用）。
    /// 遵循与 <see cref="AncestorFilterHashes.Extract"/> 相同的零假阴性不变量。
    /// </summary>
    static void ExtractRequiredAttributeBits(ComplexSelector selector, out sbyte subjectBitIndex, out sbyte ancestorBitIndex, out ulong directParentAttrBit)
    {
        subjectBitIndex = -1;
        ancestorBitIndex = -1;
        directParentAttrBit = 0;

        var subject = selector.Subject;
        if (subject.PseudoElement is { PseudoElement: PseudoElementKind.Part }) return;

        var subjectSimples = subject.Selectors;
        int subjectCount = subjectSimples.Count;
        int fallbackClass = -1;
        bool subjectHasNested = false;
        for (int i = 0; i < subjectCount; i++)
        {
            var s = subjectSimples[i];
            if (s is AttributeSelector a)
            {
                if (subjectBitIndex >= 0) continue;
                int idx = StyleElement.AttributeNameBitIndex(a.Name);
                if (idx < 0) continue;
                if (AsciiCase.EqualsIgnoreCase(a.Name, "class")) { if (fallbackClass < 0) fallbackClass = idx; }
                else subjectBitIndex = (sbyte)idx;
            }
            else if (s is LogicalSelector or NestingSelector)
            {
                subjectHasNested = true;
            }
        }
        if (subjectBitIndex < 0 && fallbackClass >= 0) subjectBitIndex = (sbyte)fallbackClass;

        int n = selector.Compounds.Count;
        if (n == 1 && !subjectHasNested) return;

        if (n >= 2 && selector.Combinators[n - 2] == Combinator.Child && selector.Compounds[n - 2].PseudoElement is null)
        {
            var parentSimples = selector.Compounds[n - 2].Selectors;
            int parentCount = parentSimples.Count;
            int parentFallback = -1;
            for (int i = 0; i < parentCount; i++)
            {
                if (parentSimples[i] is AttributeSelector a)
                {
                    int idx = StyleElement.AttributeNameBitIndex(a.Name);
                    if (idx < 0) continue;
                    if (AsciiCase.EqualsIgnoreCase(a.Name, "class")) { if (parentFallback < 0) parentFallback = idx; }
                    else { directParentAttrBit = 1UL << idx; break; }
                }
            }
            if (directParentAttrBit == 0 && parentFallback >= 0) directParentAttrBit = 1UL << parentFallback;
        }

        int budget = 32;
        int ancestorFallback = -1;
        int foundAncestor = ExtractAncestorAttributeBitIndex(selector, alreadyOnAncestor: false, depth: 0, ref budget, ref ancestorFallback);
        if (foundAncestor >= 0) ancestorBitIndex = (sbyte)foundAncestor;
        else if (ancestorFallback >= 0) ancestorBitIndex = (sbyte)ancestorFallback;
    }

    static int ExtractAncestorAttributeBitIndex(ComplexSelector selector, bool alreadyOnAncestor, int depth, ref int budget, ref int fallbackClass)
    {
        var compounds = selector.Compounds;
        var combinators = selector.Combinators;
        int last = compounds.Count - 1;
        // 含 ::part() 时祖先沿 PartHost 而非 Parent，直接放弃提取
        for (int i = 0; i <= last; i++)
            if (compounds[i].PseudoElement is { PseudoElement: PseudoElementKind.Part }) return -1;

        // 自左向右优先提取最外层祖先属性（如 :root[data-aw-reduced-motion] / [data-collapsible="icon"]），区分度最高
        for (int i = 0; i <= last; i++)
        {
            bool isAncestor = i == last
                ? alreadyOnAncestor
                : combinators[i] is Combinator.Descendant or Combinator.Child;
            var simples = compounds[i].Selectors;
            for (int j = 0; j < simples.Count; j++)
            {
                var simple = simples[j];
                switch (simple)
                {
                    case AttributeSelector a when isAncestor:
                    {
                        int idx = StyleElement.AttributeNameBitIndex(a.Name);
                        if (idx < 0) break;
                        if (AsciiCase.EqualsIgnoreCase(a.Name, "class")) { if (fallbackClass < 0) fallbackClass = idx; }
                        else return idx;
                        break;
                    }
                    case LogicalSelector { LogicalKind: LogicalKind.Is or LogicalKind.Where, Arguments.Selectors.Count: 1 } logical
                        when depth < 8 && budget > 0:
                    {
                        var inner = logical.Arguments.Selectors[0];
                        if (inner.PseudoElement is null)
                        {
                            budget--;
                            int sub = ExtractAncestorAttributeBitIndex(inner, isAncestor, depth + 1, ref budget, ref fallbackClass);
                            if (sub >= 0) return sub;
                        }
                        break;
                    }
                    case NestingSelector { Parent: { Count: 1 } parent } when depth < 8 && budget > 0:
                    {
                        var inner = parent[0];
                        if (inner.PseudoElement is null)
                        {
                            budget--;
                            int sub = ExtractAncestorAttributeBitIndex(inner, isAncestor, depth + 1, ref budget, ref fallbackClass);
                            if (sub >= 0) return sub;
                        }
                        break;
                    }
                }
            }
        }
        return -1;
    }

    /// <summary>
    /// 主体必须具备的属性（<paramref name="values"/> 非空时还必须等于其中之一）。优先取等值比较：
    /// 直接的 <c>[name=value]</c>，其次是全部分支都要求同一属性等于某值的 <c>:is() / :where()</c>，最后才是只要求存在的形式。
    /// <c>class</c> 不参与：带它的元素仍可能是「普通元素」，不能按属性跳过。
    /// </summary>
    static bool AttributeKeyOf(CompoundSelector subject, out string? name, out List<string>? values)
    {
        name = null;
        values = null;
        string? exists = null;
        foreach (var s in subject.Selectors)
        {
            switch (s)
            {
                case AttributeSelector a when !AsciiCase.EqualsIgnoreCase(a.Name, "class"):
                    if (a.Operator == AttributeOperator.Equals)
                    {
                        name = a.Name;
                        values = new List<string>(1) { a.Value };
                        return true;
                    }
                    exists ??= a.Name;
                    break;
                case LogicalSelector { LogicalKind: LogicalKind.Is or LogicalKind.Where } logical when name is null:
                    CommonAttribute(logical, out name, out values);
                    break;
            }
        }
        if (name is not null) return true;
        name = exists;
        return name is not null;
    }

    static void CommonAttribute(LogicalSelector logical, out string? name, out List<string>? values)
    {
        name = null;
        values = null;
        foreach (var branch in logical.Arguments.Selectors)
        {
            AttributeSelector? equals = null;
            if (branch.PseudoElement is null)
                foreach (var s in branch.Subject.Selectors)
                    if (s is AttributeSelector { Operator: AttributeOperator.Equals } a && !AsciiCase.EqualsIgnoreCase(a.Name, "class")
                        && (name is null || string.Equals(name, a.Name, StringComparison.Ordinal))) { equals = a; break; }
            if (equals is null) { name = null; values = null; return; }
            name = equals.Name;
            values ??= new List<string>(logical.Arguments.Selectors.Count);
            // 同一个值（大小写不敏感）只登记一次，否则一条规则会在同一元素上命中两次
            if (!values.Exists(v => AsciiCase.EqualsIgnoreCase(v, equals.Value))) values.Add(equals.Value);
        }
    }

    /// <summary>
    /// 主体是否不可能匹配任何允许参与预匹配样式共享的元素（见 <see cref="StyleElement.CanPreMatchShare"/>）。
    /// 带属性的元素可以参与预匹配共享，因此只有 <c>#id</c>、<c>:root</c> 与 <c>::part()</c> 可直接排除。
    /// </summary>
    static bool SubjectImpossibleForShareableElement(CompoundSelector subject)
    {
        if (subject.PseudoElement?.PseudoElement == PseudoElementKind.Part) return true;
        var simples = subject.Selectors;
        for (int i = 0; i < simples.Count; i++)
        {
            switch (simples[i])
            {
                case IdSelector:
                case PseudoClassSelector { PseudoClass: PseudoClass.Root }:
                    return true;
            }
        }
        return false;
    }

    static bool IsSharingBreaker(ComplexSelector selector)
    {
        if (SubjectImpossibleForShareableElement(selector.Subject)) return false;
        return IsSharingBreakerInner(selector, 0);
    }

    static bool IsSharingBreakerInner(ComplexSelector selector, int depth)
    {
        if (depth > 8) return true;
        var combinators = selector.Combinators;
        for (int i = 0; i < combinators.Count; i++)
            if (combinators[i] is Combinator.NextSibling or Combinator.SubsequentSibling) return true;
        var compounds = selector.Compounds;
        for (int i = 0; i < compounds.Count; i++)
            if (CompoundHasSharingBreaker(compounds[i], depth)) return true;
        return false;
    }

    static bool CompoundHasSharingBreaker(CompoundSelector compound, int depth)
    {
        if (compound.PseudoElement is not null && compound.PseudoElement.PseudoElement != PseudoElementKind.None) return true;
        var simples = compound.Selectors;
        for (int i = 0; i < simples.Count; i++)
        {
            switch (simples[i])
            {
                case TypeSelector:
                case UniversalSelector:
                case IdSelector:
                case ClassSelector:
                    break;
                case AttributeSelector attr:
                    if (AsciiCase.EqualsIgnoreCase(attr.Name, "class")) return true;
                    break;
                case PseudoClassSelector pcs:
                    if (pcs.PseudoClass is not (PseudoClass.Hover or PseudoClass.DragOver or PseudoClass.Active or PseudoClass.Focus
                        or PseudoClass.FocusVisible or PseudoClass.FocusWithin or PseudoClass.Disabled
                        or PseudoClass.Checked or PseudoClass.PlaceholderShown or PseudoClass.Enabled
                        or PseudoClass.Root))
                        return true;
                    break;
                case LogicalSelector ls:
                    foreach (var inner in ls.Arguments.Selectors)
                        if (IsSharingBreakerInner(inner, depth + 1)) return true;
                    break;
                case NestingSelector ns:
                    if (ns.Parent is null) return true;
                    foreach (var inner in ns.Parent.Selectors)
                        if (IsSharingBreakerInner(inner, depth + 1)) return true;
                    break;
                default:
                    return true;
            }
        }
        return false;
    }

    /// <summary>把列表中的每个选择器分别加入（同一规则的多个选择器各自匹配、各自带特异性）。</summary>
    public void Add(SelectorList list, T value)
    {
        if (list is null) throw new ArgumentNullException(nameof(list));
        // IReadOnlyList 的接口枚举器会为每条规则分配；索引遍历仍按源码顺序登记。
        var selectors = list.Selectors;
        for (int i = 0, count = selectors.Count; i < count; i++) Add(selectors[i], value);
    }

    static void AddTo(Dictionary<string, List<Entry>> map, string key, Entry entry)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<Entry>();
        list.Add(entry);
    }

    static PseudoStates ToStateBit(PseudoClass pc) => pc switch
    {
        PseudoClass.Hover => PseudoStates.Hover,
        PseudoClass.DragOver => PseudoStates.DragOver,
        PseudoClass.Active => PseudoStates.Active,
        PseudoClass.Focus => PseudoStates.Focus,
        PseudoClass.FocusVisible => PseudoStates.FocusVisible,
        PseudoClass.FocusWithin => PseudoStates.FocusWithin,
        PseudoClass.Disabled => PseudoStates.Disabled,
        PseudoClass.Checked => PseudoStates.Checked,
        PseudoClass.PlaceholderShown => PseudoStates.PlaceholderShown,
        _ => PseudoStates.None,
    };

    static void ExtractSubjectFastPath(ComplexSelector selector, BucketKind kind, string? key, PseudoElementKind targetPseudo,
        out PseudoStates requiredStates, out bool exactBucketMatch, out bool requiresRoot, out bool requiresNonClassAttr)
    {
        requiredStates = PseudoStates.None;
        requiresRoot = false;
        requiresNonClassAttr = false;
        var subject = selector.Subject;
        bool canBeExact = selector.Compounds.Count == 1
            && subject.PseudoElementStates.Count == 0
            && subject.PseudoElement?.PseudoElement != PseudoElementKind.Part
            && targetPseudo != PseudoElementKind.Vendor
            && kind != BucketKind.Part
            && kind != BucketKind.ParentClass;

        var simples = subject.Selectors;
        for (int i = 0; i < simples.Count; i++)
        {
            var s = simples[i];
            if (s is PseudoClassSelector pcs)
            {
                if (pcs.PseudoClass == PseudoClass.Root)
                {
                    requiresRoot = true;
                    canBeExact = false;
                    continue;
                }
                var bit = ToStateBit(pcs.PseudoClass);
                if (bit != PseudoStates.None)
                {
                    requiredStates |= bit;
                    continue;
                }
                canBeExact = false;
                continue;
            }
            if (s is AttributeSelector attr && !AsciiCase.EqualsIgnoreCase(attr.Name, "class"))
            {
                requiresNonClassAttr = true;
                canBeExact = false;
                continue;
            }
            if (!canBeExact) continue;
            switch (s)
            {
                case UniversalSelector:
                    break;
                case ClassSelector cs when kind == BucketKind.Class && string.Equals(cs.Name, key, StringComparison.Ordinal):
                    break;
                case IdSelector ids when kind == BucketKind.Id && string.Equals(ids.Id, key, StringComparison.Ordinal):
                    break;
                case TypeSelector ts when kind == BucketKind.Tag && AsciiCase.EqualsIgnoreCase(ts.Name, key!):
                    break;
                default:
                    canBeExact = false;
                    break;
            }
        }
        exactBucketMatch = canBeExact;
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
        var key = KeyOfCompound(subject, depth: 0);
        if (key.Item1 != BucketKind.Universal) return key;
        if (ExtractDirectParentClass(selector, depth: 0) is { } parentClass)
            return (BucketKind.ParentClass, parentClass);
        return key;
    }

    /// <summary>
    /// 通配主体但带有明确直系父级类约束的选择器（如 Tailwind 的 <c>:where(.-space-x-2 &gt; :not(:last-child))</c>、
    /// <c>.[&amp;&gt;*]:relative &gt; *</c>）：归入父级类桶，既免除全树通配扫描，又避免单个父级结构规则触发全局 <c>_universalBreaker</c>。
    /// </summary>
    static string? ExtractDirectParentClass(ComplexSelector selector, int depth)
    {
        if (depth > 8) return null;
        int n = selector.Compounds.Count;
        if (n >= 2 && selector.Combinators[n - 2] == Combinator.Child)
        {
            var parentCompound = selector.Compounds[n - 2];
            var simples = parentCompound.Selectors;
            for (int i = 0; i < simples.Count; i++)
                if (simples[i] is ClassSelector cs) return cs.Name;
        }
        if (n == 1)
        {
            var simples = selector.Subject.Selectors;
            for (int i = 0; i < simples.Count; i++)
            {
                if (simples[i] is LogicalSelector { LogicalKind: LogicalKind.Is or LogicalKind.Where, Arguments.Selectors.Count: 1 } logical)
                {
                    var inner = logical.Arguments.Selectors[0];
                    if (inner.PseudoElement is null && ExtractDirectParentClass(inner, depth + 1) is { } pc)
                        return pc;
                }
            }
        }
        return null;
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
                // （Tailwind 的 group-* / peer-* 变体都是这种形式）。多个参数时若全部分支共享同一类或标签，同样可安全借用。
                case LogicalSelector { LogicalKind: LogicalKind.Is or LogicalKind.Where } logical when depth < 8 && logical.Arguments.Selectors.Count > 0:
                {
                    var branches = logical.Arguments.Selectors;
                    if (branches.Count == 1)
                    {
                        var inner = branches[0];
                        if (inner.PseudoElement is not null) break;
                        var (k, v) = KeyOfCompound(inner.Subject, depth + 1);
                        if (k == BucketKind.Id) return (k, v);
                        if (k == BucketKind.Class) cls ??= v;
                        else if (k == BucketKind.Tag) tag ??= v;
                    }
                    else
                    {
                        var common = CommonBranchKey(branches, depth + 1);
                        if (common.Item1 == BucketKind.Class) cls ??= common.Item2;
                        else if (common.Item1 == BucketKind.Tag) tag ??= common.Item2;
                    }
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

    static (BucketKind, string?) CommonBranchKey(IReadOnlyList<ComplexSelector> branches, int depth)
    {
        BucketKind kind = BucketKind.Universal;
        string? value = null;
        for (int i = 0; i < branches.Count; i++)
        {
            var inner = branches[i];
            if (inner.PseudoElement is not null) return (BucketKind.Universal, null);
            var (k, v) = KeyOfCompound(inner.Subject, depth);
            if (k is not (BucketKind.Class or BucketKind.Tag) || v is null) return (BucketKind.Universal, null);
            if (i == 0)
            {
                kind = k;
                value = v;
            }
            else if (k != kind || !(kind == BucketKind.Tag ? AsciiCase.EqualsIgnoreCase(value!, v) : string.Equals(value, v, StringComparison.Ordinal)))
            {
                return (BucketKind.Universal, null);
            }
        }
        return (kind, value);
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
        int len = result.Count - start;
        if (len <= 1) return;
        var span = CollectionsMarshal.AsSpan(result).Slice(start, len);
        if (len <= 24)
        {
            for (int i = 1; i < len; i++)
            {
                var cur = span[i];
                int curOrder = cur.Order;
                int j = i - 1;
                if (span[j].Order <= curOrder) continue;
                while (j >= 0 && span[j].Order > curOrder)
                {
                    span[j + 1] = span[j];
                    j--;
                }
                span[j + 1] = cur;
            }
            return;
        }
        span.Sort(ByOrderComparison);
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
        var filter = default(AcceptAllFilter<T>);
        CollectMatches(element, result, pseudoElement, hasCache, ancestorBloom, ref filter, out evaluatedHas);
    }

    /// <summary>带零开销值类型过滤器的匹配收集（在匹配选择器之前剪枝，例如过滤不成立的 @media 规则）。</summary>
    internal void CollectMatches<TFilter>(StyleElement element, List<Entry> result, PseudoElementKind pseudoElement, HasMatchCache? hasCache,
        AncestorBloomFilter? ancestorBloom, ref TFilter filter, out bool evaluatedHas)
        where TFilter : struct, IEntryFilter<T>
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        if (result is null) throw new ArgumentNullException(nameof(result));
        int start = result.Count;
        (TargetsPseudoElement(pseudoElement) ? _pseudo : _normal).CollectMatches(element, result, pseudoElement, ref hasCache, ancestorBloom, ref filter, out evaluatedHas);
        SortByOrder(result, start);
    }

    /// <summary>
    /// 与 <see cref="CollectMatches{TFilter}(StyleElement, List{Entry}, PseudoElementKind, HasMatchCache?, AncestorBloomFilter?, ref TFilter, out bool)"/> 相同，
    /// 但不按出现顺序排序（结果按桶的遍历顺序）：调用方自行按优先级排序时省去一次排序。
    /// </summary>
    internal void CollectMatchesUnordered<TFilter>(StyleElement element, List<Entry> result, PseudoElementKind pseudoElement, HasMatchCache? hasCache,
        AncestorBloomFilter? ancestorBloom, ref TFilter filter, out bool evaluatedHas)
        where TFilter : struct, IEntryFilter<T>
        => (TargetsPseudoElement(pseudoElement) ? _pseudo : _normal).CollectMatches(element, result, pseudoElement, ref hasCache, ancestorBloom, ref filter, out evaluatedHas);

    static bool IsDuplicate(IReadOnlyList<string> list, int index)
    {
        var v = list[index];
        for (int j = 0; j < index; j++)
            if (string.Equals(list[j], v, StringComparison.Ordinal)) return true;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool IsDuplicateSpan(ReadOnlySpan<string> span, int index)
    {
        var v = span[index];
        for (int j = 0; j < index; j++)
            if (string.Equals(span[j], v, StringComparison.Ordinal)) return true;
        return false;
    }
}
