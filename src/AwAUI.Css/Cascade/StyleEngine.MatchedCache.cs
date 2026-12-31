using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;

namespace AwAUI.Css.Cascade;

// 匹配结果缓存（与浏览器的 matched properties cache 同理）。
//
// 匹配之后，级联与计算值只取决于：排好序的声明块（来自哪条规则、哪个声明数组、层级、层、特异性、出现顺序）、父元素的计算样式
// 与样式表编译的结果（注册属性等）。两个元素这三者相同时计算样式也相同，可以直接沿用，不再级联与计算。
// 列表、表格、卡片网格的同构行就是这种情况：它们不必是兄弟，父样式是同一个实例即可（父元素自己也常常命中缓存）。
//
// 结果还可能依赖元素本身或外部状态，这些情况不缓存（不查也不存）：
//   - 匹配时求值了容器查询（依赖容器尺寸）；
//     （求值了 :has() 可以缓存：匹配结果已在声明块里，结果标志 DependsOnHas 取决于是否求值过，它也是键的一部分）
//   - 计算用到了视口单位、env()、容器长度单位（外部状态，见 ComputedStyleFlags）；
//   - 元素有 dir 属性（direction 的表现提示）或 content 按元素求值（attr()）；
//   - 伪元素、起始样式、带动画值的求值（early）与 DevTools 记录。
// 根元素（isRoot）与 dir 表现提示（none / ltr / rtl）都纳入缓存键：主题或 RTL 切换回到已见状态时，
// 根元素直接复用同一个 ComputedStyle 实例，整棵子树因此继续按父样式引用命中缓存（避免切主题后反复分配并填满缓存）。
// @scope 的作用域近似度参与排序，也是声明块标识的一部分（匹配到同样的规则但离作用域根远近不同的元素不共用结果）。
// 字体度量单位（ex / ch / cap / ic）与 attr()：前者在字体变化时经 FontMetricsChanged 整体清空缓存，后者读取元素属性（UsedElement）不缓存。
// 动画引擎要的层级信息（哪些属性的胜出声明高于动画 / 过渡槽，CascadeLevelSink）也只取决于声明块，随结果一起缓存。
// 样式表重新编译时整体清空。
public sealed partial class StyleEngine
{
    const int InitialMatchedCacheSets = 32;   // 初始 32 组 × 8 路 = 256 槽（~2 KB），小树不浪费
    const int MaxMatchedCacheSets = 512;     // 上限 512 组 × 8 路组相联 LRU = 4096 槽，兼顾明暗主题双态命中与低常驻堆占用
    const int MatchedCacheWays = 8;
    const int RootMatchedCacheSize = 8;  // 根元素独立 8 槽 LRU，防止被任意后代元素碰撞驱逐
    const int RootMatchedSlotSentinel = int.MaxValue;

    /// <summary>
    /// 已按级联降序排好的声明块标识（24 B，原 64 B）：排序后真正影响级联与 <c>revert / revert-layer</c> 结果的只有声明数组、所在层、层级与来源。
    /// </summary>
    readonly struct BlockKey : IEquatable<BlockKey>
    {
        public BlockKey(in Block b)
        {
            Declarations = b.Declarations;
            Layer = b.Layer;
            LevelAndOrigin = (b.Level << 8) | b.OriginRank;
        }

        public readonly ParsedDeclaration[] Declarations;
        public readonly LayerNode? Layer;
        public readonly int LevelAndOrigin;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(BlockKey o)
            => ReferenceEquals(Declarations, o.Declarations) && ReferenceEquals(Layer, o.Layer) && LevelAndOrigin == o.LevelAndOrigin;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Matches(in Block b)
            => ReferenceEquals(Declarations, b.Declarations) && ReferenceEquals(Layer, b.Layer) && LevelAndOrigin == ((b.Level << 8) | b.OriginRank);

        public override bool Equals(object? obj) => obj is BlockKey k && Equals(k);
        public override int GetHashCode() => HashCodeCompat.Combine(RuntimeHelpers.GetHashCode(Declarations), LevelAndOrigin);
    }

    sealed class MatchedEntry
    {
        public uint Hash;
        public ComputedStyle Parent = null!;
        public bool EvaluatedHas;
        public bool IsRoot;
        public byte DirHint;
        public int BlockCount;
        public BlockKey[] Blocks = Array.Empty<BlockKey>();
        public ComputedStyle Result = null!;
        public VariablePlan? Plan;
        public CssPropertyId[] AboveAnimation = Array.Empty<CssPropertyId>();
        public CssPropertyId[] AboveTransition = Array.Empty<CssPropertyId>();
    }

    MatchedEntry? _lastHit;
    MatchedEntry? _lastStoredEntry;

    MatchedEntry?[] _matchedCache = new MatchedEntry?[InitialMatchedCacheSets * MatchedCacheWays];
    int _matchedCacheSets = InitialMatchedCacheSets;
    int _matchedCachePopulated;
    readonly MatchedEntry?[] _rootMatchedCache = new MatchedEntry?[RootMatchedCacheSize];
    readonly List<CssPropertyId> _aboveAnimScratch = new();
    readonly List<CssPropertyId> _aboveTransScratch = new();
    int _matchedCacheGeneration = -1;
    long _matchedCacheInputGeneration = -1;
    uint _lastMatchedHash;

    /// <summary>缓存命中次数（测试与诊断）。</summary>
    internal long MatchedCacheHits { get; private set; }

    /// <summary>测试用：关闭匹配结果缓存（对照）。</summary>
    internal bool MatchedCacheEnabled { get; set; } = true;

    // 视口与环境（vw/vh、env()、light-dark()、系统颜色）在 EnvironmentChanged() 时递增 _inputGeneration 并整表清空，
    // 因此它们在环境不变期间（例如应用内主题/RTL 切换）可以安全缓存；只有容器查询尺寸按祖先盒变化而不缓存。
    const ComputedStyleFlags UncacheableFlags = ComputedStyleFlags.DependsOnContainer;

    /// <summary>dir 属性的表现提示编码：0 无 / 其他，1 ltr，2 rtl。</summary>
    static byte DirHintOf(StyleElement element)
    {
        if (element.GetAttribute("dir") is not { } dir) return 0;
        if (string.Equals(dir, "rtl", StringComparison.OrdinalIgnoreCase)) return 2;
        if (string.Equals(dir, "ltr", StringComparison.OrdinalIgnoreCase)) return 1;
        return 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool ParentBlockifiesChildren(CssDisplay d) =>
        d is CssDisplay.Flex or CssDisplay.InlineFlex or CssDisplay.Grid or CssDisplay.InlineGrid or CssDisplay.WebkitBox or CssDisplay.WebkitInlineBox;

    /// <summary>
    /// 两个父样式的继承输入（以及块级化子元素的 display 标志）是否完全等价。
    /// 子元素未对非继承属性使用 <c>inherit</c> 时，计算结果仅依赖这组继承输入，父元素的非继承属性变化（如 hover 背景、宽度、透明度）不会击穿缓存。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool SameInheritedParent(ComputedStyle a, ComputedStyle b) =>
        ReferenceEquals(a, b)
        || (ReferenceEquals(a.FontGroup, b.FontGroup)
            && ReferenceEquals(a.TextGroup, b.TextGroup)
            && ReferenceEquals(a.InteractionGroup, b.InteractionGroup)
            && ReferenceEquals(a.CustomProperties, b.CustomProperties)
            && a.RootFontSize == b.RootFontSize
            && a.RootLineHeight == b.RootLineHeight
            && ParentBlockifiesChildren(a.Display) == ParentBlockifiesChildren(b.Display));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint InheritedParentHash(ComputedStyle parent)
    {
        uint h = unchecked((uint)RuntimeHelpers.GetHashCode(parent.FontGroup) * 2654435761u
            ^ (uint)RuntimeHelpers.GetHashCode(parent.TextGroup) * 2246822519u
            ^ (uint)RuntimeHelpers.GetHashCode(parent.InteractionGroup) * 3266489917u
            ^ (uint)RuntimeHelpers.GetHashCode(parent.CustomProperties) * 668265263u);
        h = unchecked((h ^ (uint)parent.RootFontSize.GetHashCode()) * 16777619u);
        h = unchecked((h ^ (uint)parent.RootLineHeight.GetHashCode()) * 16777619u);
        if (ParentBlockifiesChildren(parent.Display)) h ^= 0x9E3779B9u;
        return h;
    }

    /// <summary>当前匹配结果（<see cref="_blockBuf"/>）与 <paramref name="parent"/> 的缓存组起始槽位；不可缓存时返回 -1。</summary>
    int MatchedCacheSlot(StyleElement element, ComputedStyle parent, bool isRoot, out sbyte dirHint)
    {
        dirHint = -1;
        if (!MatchedCacheEnabled || _usedContainer || parent.IsAnimatedSample) return -1;
        // CanPreMatchShare 已排除了 dir 属性，直接跳过虚调用 GetAttribute("dir")
        byte dh = element.CanPreMatchShare ? (byte)0 : DirHintOf(element);
        dirHint = (sbyte)dh;
        if (_matchedCacheGeneration != _compileGeneration || _matchedCacheInputGeneration != _inputGeneration)
        {
            Array.Clear(_matchedCache, 0, _matchedCache.Length);
            Array.Clear(_rootMatchedCache, 0, _rootMatchedCache.Length);
            _matchedCachePopulated = 0;
            _matchedCacheGeneration = _compileGeneration;
            _matchedCacheInputGeneration = _inputGeneration;
        }
        if (isRoot) return RootMatchedSlotSentinel;
        uint h = unchecked(InheritedParentHash(parent) ^ (uint)((_evaluatedHas ? 1 : 0) | (dh << 1)));
        var blocks = _blockBuf;
        var order = _blockOrder;
        int n = _blockCount;
        for (int i = 0; i < n; i++)
        {
            ref readonly var b = ref blocks[order[i]];
            h = unchecked((h ^ (uint)RuntimeHelpers.GetHashCode(b.Declarations)) * 16777619u ^ (uint)((b.Level << 8) | b.OriginRank));
        }
        // 先混合高位再取组下标，避免低位相近的声明、父分组在小表中相互驱逐。
        h ^= h >> 16;
        _lastMatchedHash = h;
        return (int)(h & (uint)(_matchedCacheSets - 1)) * MatchedCacheWays;
    }

    bool EntryMatches(MatchedEntry e, ComputedStyle parent, bool isRoot, byte dirHint)
    {
        int count = _blockCount;
        if (e.IsRoot != isRoot || e.DirHint != dirHint
            || e.EvaluatedHas != _evaluatedHas || e.BlockCount != count) return false;
        if (!ReferenceEquals(e.Parent, parent))
        {
            if (isRoot || (e.Result.Flags & ComputedStyleFlags.InheritsNonInherited) != 0 || !SameInheritedParent(e.Parent, parent))
                return false;
        }
        var blocks = _blockBuf;
        var order = _blockOrder;
        var keys = e.Blocks;
        for (int i = 0; i < count; i++)
            if (!keys[i].Matches(in blocks[order[i]])) return false;
        return true;
    }

    // 只在最大表满组时探测。取主索引之外的高位确定奇数步长，避免主组冲突的
    // 所有键又挤进同一个相邻组。查找和存入顺序相同，组内没有空洞。
    const int ExtraProbes = 2;
    int NextMatchedSet(int start) => (start + ((int)(_lastMatchedHash >> 16) | 1) * MatchedCacheWays)
        & (MaxMatchedCacheSets * MatchedCacheWays - 1);

    /// <summary>槽位组中是否有与当前匹配结果和父样式相同的项；命中时按 LRU 提升到组首。</summary>
    ComputedStyle? MatchedCacheLookup(int slot, ComputedStyle parent, bool isRoot, byte dirHint)
    {
        MatchedEntry?[] table;
        int start, count;
        if (slot == RootMatchedSlotSentinel)
        {
            table = _rootMatchedCache;
            start = 0;
            count = RootMatchedCacheSize;
        }
        else
        {
            table = _matchedCache;
            start = slot;
            count = MatchedCacheWays;
        }
        for (int probe = 0; ; probe++)
        {
            for (int i = 0; i < count; i++)
            {
                var e = table[start + i];
                if (e is null) return null;
                if (!isRoot && e.Hash != _lastMatchedHash) continue;
                if (!EntryMatches(e, parent, isRoot, dirHint)) continue;
                if (i > 0)
                {
                    for (int j = i; j > 0; j--) table[start + j] = table[start + j - 1];
                    table[start] = e;
                }
                _lastHit = e;
                return e.Result;
            }
            if (isRoot || probe == ExtraProbes || _matchedCacheSets != MaxMatchedCacheSets) return null;
            start = NextMatchedSet(start);
        }
    }

    void MatchedCacheStore(int slot, ComputedStyle parent, bool isRoot, byte dirHint, ComputedStyle result)
    {
        _lastStoredEntry = null;
        if (result.IsAnimatedSample || (result.Flags & UncacheableFlags) != 0 || _computer.UsedElement) return;
        MatchedEntry?[] table;
        int start, count;
        if (slot == RootMatchedSlotSentinel)
        {
            table = _rootMatchedCache;
            start = 0;
            count = RootMatchedCacheSize;
        }
        else
        {
            // 按需扩容（32 → 128 → 512 组）：重哈希保留既有热项，避免扩容瞬间冷启动风暴
            if (_matchedCachePopulated >= _matchedCache.Length / 2 && _matchedCacheSets < MaxMatchedCacheSets)
            {
                var oldTable = _matchedCache;
                int newSets = Math.Min(_matchedCacheSets * 4, MaxMatchedCacheSets);
                var newTable = new MatchedEntry?[newSets * MatchedCacheWays];
                int populated = 0;
                uint mask = (uint)(newSets - 1);
                for (int i = 0; i < oldTable.Length; i++)
                {
                    var oldEntry = oldTable[i];
                    if (oldEntry is null) continue;
                    int dst = (int)(oldEntry.Hash & mask) * MatchedCacheWays;
                    for (int w = 0; w < MatchedCacheWays; w++)
                    {
                        if (newTable[dst + w] is null)
                        {
                            newTable[dst + w] = oldEntry;
                            populated++;
                            break;
                        }
                    }
                }
                _matchedCacheSets = newSets;
                _matchedCache = newTable;
                _matchedCachePopulated = populated;
                slot = (int)(_lastMatchedHash & mask) * MatchedCacheWays;
            }
            table = _matchedCache;
            start = slot;
            count = MatchedCacheWays;
            if (_matchedCacheSets == MaxMatchedCacheSets && table[slot + count - 1] is not null)
            {
                int candidate = slot;
                for (int probe = 0; probe < ExtraProbes; probe++)
                {
                    candidate = NextMatchedSet(candidate);
                    if (table[candidate + count - 1] is null) { start = candidate; break; }
                }
            }
        }
        // 若组末将被驱逐，原地复用其 MatchedEntry 与 BlockKey[] 缓冲，避免缓存未命中时持续分配
        var entry = table[start + count - 1];
        if (entry is null)
        {
            entry = new MatchedEntry();
            if (slot != RootMatchedSlotSentinel) _matchedCachePopulated++;
        }
        else if (ReferenceEquals(entry, _lastHit)) entry = new MatchedEntry();

        int blockCount = _blockCount;
        var keys = entry.Blocks;
        if (keys.Length < blockCount || keys.Length > blockCount * 2 + 16)
            keys = entry.Blocks = blockCount == 0 ? Array.Empty<BlockKey>() : new BlockKey[blockCount];
        var blocks = _blockBuf;
        var order = _blockOrder;
        for (int i = 0; i < blockCount; i++) keys[i] = new BlockKey(in blocks[order[i]]);
        entry.BlockCount = blockCount;

        // 层级信息（仅当存在高于 animation 层的声明块时才扫描 _touched，常规样式零循环）
        entry.Hash = _lastMatchedHash;
        if (blockCount > 0 && blocks[order[0]].Level > LevelAnimation)
        {
            _aboveAnimScratch.Clear();
            _aboveTransScratch.Clear();
            var touched = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_touched);
            for (int i = 0; i < touched.Length; i++)
            {
                int id = touched[i];
                ref var s = ref _slots[id];
                if (s.State != SlotState.Decided) continue;
                if (s.Level > LevelAnimation) _aboveAnimScratch.Add((CssPropertyId)id);
                if (s.Level > LevelTransition) _aboveTransScratch.Add((CssPropertyId)id);
            }
            entry.AboveAnimation = _aboveAnimScratch.Count == 0 ? Array.Empty<CssPropertyId>() : _aboveAnimScratch.ToArray();
            entry.AboveTransition = _aboveTransScratch.Count == 0 ? Array.Empty<CssPropertyId>() : _aboveTransScratch.ToArray();
        }
        else
        {
            entry.AboveAnimation = Array.Empty<CssPropertyId>();
            entry.AboveTransition = Array.Empty<CssPropertyId>();
        }
        entry.Parent = parent;
        entry.EvaluatedHas = _evaluatedHas;
        entry.Plan = LastVariablePlan;
        entry.IsRoot = isRoot;
        entry.DirHint = dirHint;
        entry.Result = result;

        for (int i = count - 1; i > 0; i--) table[start + i] = table[start + i - 1];
        table[start] = entry;
        _lastStoredEntry = entry;
    }

    /// <summary>
    /// 命中时的结果：与元素当前的样式对齐（与 Compute 末尾相同）——内容相同的分组沿用元素自己的实例，全部相同时返回它本身，
    /// 引用比较因此继续表示「没有变化」；否则返回缓存的样式（与同样匹配结果的其他元素共用）。
    /// </summary>
    ComputedStyle MatchedCacheReuse(ComputedStyle cached, ComputedStyle parent, Animation.CascadeLevelSink? levels)
    {
        MatchedCacheHits++;
        var hit = _lastHit!;
        LastVariablePlan = hit.Plan;
        if (levels is not null)
        {
            levels.Clear();
            if (hit.AboveAnimation.Length > 0) levels.AboveAnimation.AddRange(hit.AboveAnimation);
            if (hit.AboveTransition.Length > 0) levels.AboveTransition.AddRange(hit.AboveTransition);
        }
        if (_previous is not { } previous || ReferenceEquals(previous, cached) || ReferenceEquals(previous, parent)) return cached;
        return ComputedStyle.ValueEquals(cached, previous) ? previous : cached;
    }
}
