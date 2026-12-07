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
    const int InitialMatchedCacheSets = 64;   // 初始 64 组 × 4 路 = 256 槽（~2 KB），小树不浪费 64 KB
    const int MaxMatchedCacheSets = 2048;     // 上限 2048 组 × 4 路组相联 LRU = 8192 槽，消除大型 Tailwind 树碰撞抖动
    const int MatchedCacheWays = 4;
    const int RootMatchedCacheSize = 8;  // 根元素独立 8 槽 LRU，防止被任意后代元素碰撞驱逐
    const int RootMatchedSlotSentinel = int.MaxValue;

    /// <summary>参与级联的声明块的标识（不含匹配记录与选择器：它们只影响诊断）。</summary>
    readonly struct BlockKey : IEquatable<BlockKey>
    {
        public BlockKey(in Block b)
        {
            Declarations = b.Declarations;
            Rule = b.Rule;
            Layer = b.Layer;
            Level = b.Level;
            LayerKey = b.LayerKey;
            Specificity = b.Specificity;
            Proximity = b.Proximity;
            Order = b.Order;
            OriginRank = b.OriginRank;
        }

        public readonly ParsedDeclaration[] Declarations;
        public readonly CompiledRule? Rule;
        public readonly LayerNode? Layer;
        public readonly int Level;
        public readonly int LayerKey;
        public readonly Specificity Specificity;
        public readonly int Proximity;
        public readonly int Order;
        public readonly byte OriginRank;

        public bool Equals(BlockKey o) => Matches(o.Declarations, o.Rule, o.Layer, o.Level, o.LayerKey, o.Specificity, o.Proximity, o.Order, o.OriginRank);

        public bool Matches(in Block b) => Matches(b.Declarations, b.Rule, b.Layer, b.Level, b.LayerKey, b.Specificity, b.Proximity, b.Order, b.OriginRank);

        bool Matches(ParsedDeclaration[] declarations, CompiledRule? rule, LayerNode? layer, int level, int layerKey, Specificity specificity, int proximity,
            int order, byte originRank)
            => ReferenceEquals(Declarations, declarations) && ReferenceEquals(Rule, rule) && ReferenceEquals(Layer, layer)
               && Level == level && LayerKey == layerKey && Specificity.Equals(specificity) && Proximity == proximity && Order == order && OriginRank == originRank;

        public override bool Equals(object? obj) => obj is BlockKey k && Equals(k);
        public override int GetHashCode() => HashCodeCompat.Combine(RuntimeHelpers.GetHashCode(Declarations), Level, Order);
    }

    sealed class MatchedEntry
    {
        public ComputedStyle Parent = null!;
        public bool EvaluatedHas;
        public bool IsRoot;
        public byte DirHint;
        public int BlockCount;
        public BlockKey[] Blocks = Array.Empty<BlockKey>();
        public ComputedStyle Result = null!;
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

    /// <summary>当前匹配结果（<see cref="_blocks"/>）与 <paramref name="parent"/> 的缓存组起始槽位；不可缓存时返回 -1。</summary>
    int MatchedCacheSlot(StyleElement element, ComputedStyle parent, bool isRoot, out sbyte dirHint)
    {
        dirHint = -1;
        if (!MatchedCacheEnabled || _usedContainer || parent.IsAnimatedSample) return -1;
        byte dh = DirHintOf(element);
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
        uint h = unchecked((uint)RuntimeHelpers.GetHashCode(parent) * 2654435761u ^ (uint)((_evaluatedHas ? 1 : 0) | (dh << 1)));
        var blocks = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_blocks);
        for (int i = 0; i < blocks.Length; i++)
        {
            ref readonly var b = ref blocks[i];
            h = unchecked((h ^ (uint)RuntimeHelpers.GetHashCode(b.Declarations)) * 16777619u ^ (uint)b.Order);
            h = unchecked((h ^ (uint)b.Specificity.GetHashCode()) * 16777619u);
        }
        _lastMatchedHash = h;
        return (int)(h & (uint)(_matchedCacheSets - 1)) * MatchedCacheWays;
    }

    bool EntryMatches(MatchedEntry e, ComputedStyle parent, bool isRoot, byte dirHint)
    {
        int count = _blocks.Count;
        if (!ReferenceEquals(e.Parent, parent) || e.IsRoot != isRoot || e.DirHint != dirHint
            || e.EvaluatedHas != _evaluatedHas || e.BlockCount != count) return false;
        var blocks = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_blocks);
        var keys = e.Blocks;
        for (int i = 0; i < count; i++)
            if (!keys[i].Matches(in blocks[i])) return false;
        return true;
    }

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
        for (int i = 0; i < count; i++)
        {
            var e = table[start + i];
            if (e is null) return null;
            if (!EntryMatches(e, parent, isRoot, dirHint)) continue;
            if (i > 0)
            {
                for (int j = i; j > 0; j--) table[start + j] = table[start + j - 1];
                table[start] = e;
            }
            _lastHit = e;
            return e.Result;
        }
        return null;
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
            // 按需扩容（64 → 256 → 1024 → 2048 组）：小型界面常驻仅 2 KB，大型树自动扩至 8192 槽
            if (_matchedCachePopulated >= _matchedCacheSets * 2 && _matchedCacheSets < MaxMatchedCacheSets)
            {
                _matchedCacheSets = Math.Min(_matchedCacheSets * 4, MaxMatchedCacheSets);
                _matchedCache = new MatchedEntry?[_matchedCacheSets * MatchedCacheWays];
                _matchedCachePopulated = 0;
                slot = (int)(_lastMatchedHash & (uint)(_matchedCacheSets - 1)) * MatchedCacheWays;
            }
            table = _matchedCache;
            start = slot;
            count = MatchedCacheWays;
        }
        // 若组末将被驱逐，原地复用其 MatchedEntry 与 BlockKey[] 缓冲，避免缓存未命中时持续分配
        var entry = table[start + count - 1];
        if (entry is null)
        {
            entry = new MatchedEntry();
            if (slot != RootMatchedSlotSentinel) _matchedCachePopulated++;
        }
        else if (ReferenceEquals(entry, _lastHit)) entry = new MatchedEntry();

        int blockCount = _blocks.Count;
        var keys = entry.Blocks;
        if (keys.Length < blockCount) keys = entry.Blocks = new BlockKey[blockCount];
        var blocks = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_blocks);
        for (int i = 0; i < blockCount; i++) keys[i] = new BlockKey(in blocks[i]);
        entry.BlockCount = blockCount;

        // 层级信息（与 ReportLevels 相同；槽位在 ResetSlots 之前仍然有效）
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
        entry.Parent = parent;
        entry.EvaluatedHas = _evaluatedHas;
        entry.IsRoot = isRoot;
        entry.DirHint = dirHint;
        entry.Result = result;
        entry.AboveAnimation = _aboveAnimScratch.Count == 0 ? Array.Empty<CssPropertyId>() : _aboveAnimScratch.ToArray();
        entry.AboveTransition = _aboveTransScratch.Count == 0 ? Array.Empty<CssPropertyId>() : _aboveTransScratch.ToArray();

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
        if (levels is not null)
        {
            levels.Clear();
            levels.AboveAnimation.AddRange(_lastHit!.AboveAnimation);
            levels.AboveTransition.AddRange(_lastHit.AboveTransition);
        }
        if (_previous is not { } previous || ReferenceEquals(previous, cached) || ReferenceEquals(previous, parent)) return cached;
        var b = _builder;
        b.ResetGroupsFrom(cached);
        if (b.ShareEqualGroups(previous) && ReferenceEquals(cached.CustomProperties, previous.CustomProperties)
            && cached.RootFontSize == previous.RootFontSize && cached.RootLineHeight == previous.RootLineHeight && cached.Flags == previous.Flags)
            return previous;
        return cached;
    }
}
