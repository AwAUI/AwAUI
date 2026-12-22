using System;
using System.Collections.Generic;
using AwAUI.Css.Syntax;
using AwAUI.Css.Values;

namespace AwAUI.Css.Cascade;

/// <summary>
/// 自定义属性（<c>--*</c>）的计算值映射：持久化结构，子元素共享父元素的映射并只记录差异（design/16）。
/// 值是已完成 <c>var()</c> 替换的组件值；被移除（guaranteed-invalid）的属性以 null 差异记录。
/// 链长超过上限时压平，查找开销有界。
/// </summary>
public sealed class CustomPropertyMap
{
    const int MaxChainDepth = 8;
    const int SmallArrayThreshold = 4;

    /// <summary>空映射（初始样式）。</summary>
    public static readonly CustomPropertyMap Empty = new(null, null, null, 0);

    readonly CustomPropertyMap? _parent;
    // 紧凑本层存储：0 项时 _singleKey == null && _own == null；1 项时 _singleKey != null 且 _own 为 CustomPropertyValue?（含 null 墓碑）；
    // 2..4 项时 _singleKey == null && _own 为 KeyValuePair<string, CustomPropertyValue?>[]；>=5 项时 _own 为 Dictionary<string, CustomPropertyValue?>。
    readonly string? _singleKey;
    readonly object? _own;
    readonly int _depth;

    // 构造时的输入（父映射与差异）：用于判断再次构造会不会得到相同的映射（见 Matches）。
    // 链未压平时差异就是本层存储；压平后本层是合并结果，另存一份差异。
    CustomPropertyMap? _base;
    Dictionary<string, CustomPropertyValue?>? _changes;

    CustomPropertyMap(CustomPropertyMap? parent, string? singleKey, object? own, int depth)
    {
        _parent = parent;
        _singleKey = singleKey;
        _own = own;
        _depth = depth;
    }

    static (string? SingleKey, object? Own) Pack(Dictionary<string, CustomPropertyValue?> values)
    {
        int count = values.Count;
        if (count == 0) return (null, null);
        if (count == 1)
        {
            foreach (var kv in values) return (kv.Key, kv.Value);
        }
        if (count <= SmallArrayThreshold)
        {
            var arr = new KeyValuePair<string, CustomPropertyValue?>[count];
            int i = 0;
            foreach (var kv in values) arr[i++] = kv;
            return (null, arr);
        }
        return (null, new Dictionary<string, CustomPropertyValue?>(values, StringComparer.Ordinal));
    }

    int OwnCount => _singleKey is not null ? 1
        : _own is KeyValuePair<string, CustomPropertyValue?>[] arr ? arr.Length
        : _own is Dictionary<string, CustomPropertyValue?> dict ? dict.Count : 0;

    bool TryGetOwn(string name, out CustomPropertyValue? value)
    {
        if (_singleKey is not null)
        {
            if (string.Equals(_singleKey, name, StringComparison.Ordinal))
            {
                value = (CustomPropertyValue?)_own;
                return true;
            }
            value = null;
            return false;
        }
        if (_own is KeyValuePair<string, CustomPropertyValue?>[] arr)
        {
            for (int i = 0; i < arr.Length; i++)
            {
                if (string.Equals(arr[i].Key, name, StringComparison.Ordinal))
                {
                    value = arr[i].Value;
                    return true;
                }
            }
            value = null;
            return false;
        }
        if (_own is Dictionary<string, CustomPropertyValue?> dict)
            return dict.TryGetValue(name, out value);
        value = null;
        return false;
    }

    void CopyOwnTo(Dictionary<string, CustomPropertyValue?> dst)
    {
        if (_singleKey is not null)
        {
            dst.TryAdd(_singleKey, (CustomPropertyValue?)_own);
            return;
        }
        if (_own is KeyValuePair<string, CustomPropertyValue?>[] arr)
        {
            for (int i = 0; i < arr.Length; i++) dst.TryAdd(arr[i].Key, arr[i].Value);
            return;
        }
        if (_own is Dictionary<string, CustomPropertyValue?> dict)
        {
            foreach (var kv in dict) dst.TryAdd(kv.Key, kv.Value);
        }
    }

    /// <summary>
    /// 本元素上取了非初始值的「不继承」已注册属性（<c>@property … inherits: false</c>）：子元素的映射要把它们重置为初始值。
    /// 大多数元素为 null。
    /// </summary>
    internal string[]? NonInheritedNames { get; private set; }

    /// <summary>不带父链的映射（已注册属性的初始值等）。</summary>
    internal static CustomPropertyMap CreateFlat(Dictionary<string, CustomPropertyValue?> values)
    {
        if (values.Count == 0) return Empty;
        var (sk, own) = Pack(values);
        return new CustomPropertyMap(null, sk, own, 0);
    }

    /// <summary>与 <see cref="Create"/> 相同，并记录本元素设置的不继承已注册属性。</summary>
    internal static CustomPropertyMap Create(CustomPropertyMap parent, Dictionary<string, CustomPropertyValue?> changes, string[]? nonInherited)
    {
        if (changes.Count == 0 && nonInherited is null) return parent;
        var m = changes.Count == 0 ? new CustomPropertyMap(parent, null, null, parent._depth + 1) : Create(parent, changes);
        if (ReferenceEquals(m, parent)) m = new CustomPropertyMap(parent, null, null, parent._depth + 1);
        m.NonInheritedNames = nonInherited;
        m._base = parent;
        if (m._parent is null) m._changes = new Dictionary<string, CustomPropertyValue?>(changes, StringComparer.Ordinal);
        return m;
    }

    /// <summary>
    /// 以 <paramref name="parent"/>、<paramref name="changes"/> 与 <paramref name="nonInherited"/> 调用 <see cref="Create(CustomPropertyMap, Dictionary{string, CustomPropertyValue?}, string[])"/>
    /// 是否会得到与本映射内容相同的映射：同一个父映射，差异的名称相同、值逐个等价（<see cref="SameValue"/>），不继承的名称相同。
    /// 成立时可以直接复用本映射（引用不变，依赖映射引用的缓存与「样式没有变化」的判断因此继续有效）。
    /// </summary>
    internal bool Matches(CustomPropertyMap parent, Dictionary<string, CustomPropertyValue?> changes, IReadOnlyList<string>? nonInherited)
    {
        if (!ReferenceEquals(_base, parent)) return false;
        if (_changes is { } ch)
        {
            if (ch.Count != changes.Count) return false;
            foreach (var kv in changes)
                if (!ch.TryGetValue(kv.Key, out var v) || !SameValue(v, kv.Value)) return false;
        }
        else
        {
            if (OwnCount != changes.Count) return false;
            foreach (var kv in changes)
                if (!TryGetOwn(kv.Key, out var v) || !SameValue(v, kv.Value)) return false;
        }
        var names = NonInheritedNames;
        if (names is null || nonInherited is null) return names is null && nonInherited is null;
        if (names.Length != nonInherited.Count) return false;
        for (int i = 0; i < names.Length; i++)
            if (!string.Equals(names[i], nonInherited[i], StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>
    /// 两个计算值是否等价：同一实例，或组件值逐个结构相同（含 <c>var()</c> 的值每次替换都得到新实例，内容通常不变）。
    /// 源位置不参与比较；url 记号与 url() 函数只按引用比较（相对地址的解析取决于来源样式表）。
    /// </summary>
    internal static bool SameValue(CustomPropertyValue? a, CustomPropertyValue? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.HasReferences != b.HasReferences) return false;
        return SameTokens(a.Tokens, b.Tokens);
    }

    static bool SameTokens(IReadOnlyList<CssComponentValue> a, IReadOnlyList<CssComponentValue> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!SameComponent(a[i], b[i])) return false;
        return true;
    }

    static bool SameComponent(CssComponentValue a, CssComponentValue b)
    {
        if (ReferenceEquals(a, b)) return true;
        switch (a)
        {
            case CssToken x when b is CssToken y:
                return x.Type == y.Type && x.Type is not (CssTokenType.Url or CssTokenType.BadUrl)
                    && x.Delim == y.Delim && x.Number.Equals(y.Number) && x.NumberType == y.NumberType && x.HasSign == y.HasSign
                    && x.HashType == y.HashType && string.Equals(x.Value, y.Value, StringComparison.Ordinal)
                    && string.Equals(x.Unit, y.Unit, StringComparison.Ordinal);
            case CssFunction x when b is CssFunction y:
                return string.Equals(x.Name, y.Name, StringComparison.Ordinal) && x.IsClosed == y.IsClosed
                    && !string.Equals(x.Name, "url", StringComparison.OrdinalIgnoreCase)
                    && SameTokens(x.Arguments, y.Arguments);
            case CssSimpleBlock x when b is CssSimpleBlock y:
                return x.Open == y.Open && x.IsClosed == y.IsClosed && SameTokens(x.Values, y.Values);
            default:
                return false;
        }
    }

    /// <summary>在 <paramref name="parent"/> 上应用差异（值为 null 表示移除）。差异为空时返回 parent 本身。</summary>
    internal static CustomPropertyMap Create(CustomPropertyMap parent, Dictionary<string, CustomPropertyValue?> changes)
    {
        if (changes.Count == 0) return parent;
        if (parent._depth + 1 < MaxChainDepth)
        {
            var (sk, own) = Pack(changes);
            return new CustomPropertyMap(parent, sk, own, parent._depth + 1);
        }
        // 压平：直接沿父链自下而上写入（跳过已由更近层覆盖或删除的键），省去 Enumerate() 的临时字典、列表与 O(N log N) 排序
        var flat = new Dictionary<string, CustomPropertyValue?>(StringComparer.Ordinal);
        foreach (var kv in changes)
            flat[kv.Key] = kv.Value;
        for (var m = parent; m is not null; m = m._parent)
            m.CopyOwnTo(flat);
        // 移除值为 null 的删除标记（根层平面字典不再需要墓碑）
        List<string>? toRemove = null;
        foreach (var kv in flat)
            if (kv.Value is null) (toRemove ??= new()).Add(kv.Key);
        if (toRemove is not null)
            for (int i = 0; i < toRemove.Count; i++) flat.Remove(toRemove[i]);
        if (flat.Count == 0) return Empty;
        var (fsk, frown) = flat.Count <= SmallArrayThreshold ? Pack(flat) : ((string?)null, (object)flat);
        return new CustomPropertyMap(null, fsk, frown, 0);
    }

    /// <summary>查找自定义属性的计算值；未定义或无效返回 false。</summary>
    public bool TryGetValue(string name, out CustomPropertyValue value)
    {
        for (var m = this; m is not null; m = m._parent)
        {
            if (m.TryGetOwn(name, out var v))
            {
                value = v!;
                return v is not null;
            }
        }
        value = null!;
        return false;
    }

    /// <summary>取值的 CSS 文本；未定义返回 null。</summary>
    public string? GetText(string name) => TryGetValue(name, out var v) ? v.ToString() : null;

    /// <summary>全部有效的自定义属性（按名称排序，DevTools 的 getVariables）。</summary>
    public IReadOnlyList<KeyValuePair<string, CustomPropertyValue>> Enumerate()
    {
        var seen = new Dictionary<string, CustomPropertyValue?>(StringComparer.Ordinal);
        for (var m = this; m is not null; m = m._parent)
            m.CopyOwnTo(seen);
        var list = new List<KeyValuePair<string, CustomPropertyValue>>(seen.Count);
        foreach (var kv in seen)
            if (kv.Value is not null) list.Add(new KeyValuePair<string, CustomPropertyValue>(kv.Key, kv.Value));
        list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        return list;
    }

    /// <summary>有效属性个数。</summary>
    public int Count
    {
        get
        {
            if (_parent is null)
            {
                if (_singleKey is not null) return _own is not null ? 1 : 0;
                if (_own is KeyValuePair<string, CustomPropertyValue?>[] arr)
                {
                    int n = 0;
                    for (int i = 0; i < arr.Length; i++) if (arr[i].Value is not null) n++;
                    return n;
                }
                if (_own is Dictionary<string, CustomPropertyValue?> dict)
                {
                    int n = 0;
                    foreach (var kv in dict) if (kv.Value is not null) n++;
                    return n;
                }
                return 0;
            }
            var seen = new Dictionary<string, CustomPropertyValue?>(StringComparer.Ordinal);
            for (var m = this; m is not null; m = m._parent)
                m.CopyOwnTo(seen);
            int count = 0;
            foreach (var kv in seen) if (kv.Value is not null) count++;
            return count;
        }
    }
}

/// <summary>
/// <c>var()</c> / <c>env()</c> 替换（CSS Variables 1）：逐元素解析自定义属性的依赖，检测循环（循环中的属性都变为无效），
/// 并限制替换结果的规模与嵌套深度，防止「十亿笑声」式的指数膨胀与栈溢出。
/// </summary>
internal sealed class VariableResolver
{
    /// <summary>替换结果的最大组件值总数（递归计数）。</summary>
    public const int MaxTokens = 65536;

    /// <summary>替换过程（自定义属性引用链 + 组件嵌套）的最大递归深度。</summary>
    public const int MaxDepth = 512;

    /// <summary>
    /// 一个元素上全部替换（所有自定义属性与普通属性）合计的组件值上限：大量自定义属性各自接近
    /// <see cref="MaxTokens"/> 时，总内存也保持有界。超出后其余引用都按无效处理。
    /// </summary>
    public const int MaxTokensPerElement = 1 << 20;

    enum State : byte { Unresolved, InProgress, Resolved }

    sealed class Entry
    {
        public CssValue Declared = null!;
        public State State;
        public bool InCycle;
        public CustomPropertyValue? Result;
    }

    readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    readonly List<Entry> _stack = new();
    CustomPropertyMap _parent = CustomPropertyMap.Empty;
    CssEnvironment _environment = null!;
    CustomPropertyRegistry _registry = CustomPropertyRegistry.Empty;
    StyleComputer? _computer;
    int _depth;
    int _elementBudget;
    bool _ownMap;

    /// <summary>本元素的计算中是否用到了 env()。</summary>
    public bool UsedEnvironment { get; private set; }

    /// <summary>
    /// 本元素上 <c>attr()</c> 读取元素属性的累计次数（替换前后比较即知某次替换的结果是否依赖元素本身，依赖时不能按映射缓存）。
    /// 读取时同时标记 <see cref="StyleComputer.UsedElement"/>（匹配结果缓存因此不缓存该元素）。
    /// </summary>
    public int AttributeReads { get; private set; }

    /// <summary>正在替换的组件位于产生 URL 的函数（url()、image-set() …）之内的深度：其中不能使用 attr() 的结果。</summary>
    int _urlDepth;

    /// <summary>当前替换是否用到了 attr() 的结果（直接或经由引用了它的自定义属性）。</summary>
    bool _tainted;

    public void Begin(CustomPropertyMap parent, CssEnvironment environment) => Begin(parent, environment, CustomPropertyRegistry.Empty, null);

    /// <summary>
    /// 开始一个元素。已注册属性（<paramref name="registry"/>）：不继承的取初始值而不是父值；带类型的在替换后按语法校验并计算
    /// （长度换算用 <paramref name="computer"/> 当前的字体大小，见 <see cref="StyleEngine"/> 的计算顺序）。
    /// </summary>
    public void Begin(CustomPropertyMap parent, CssEnvironment environment, CustomPropertyRegistry registry, StyleComputer? computer)
        => Begin(parent, environment, registry, computer, ownMap: false);

    /// <summary>
    /// <paramref name="ownMap"/> 为 true 时 <paramref name="parent"/> 是元素自己已计算的映射（动画关键帧在元素的计算样式上求值）：
    /// 未声明的属性（含不继承的已注册属性）直接取映射中的值，不重置为初始值。
    /// </summary>
    public void Begin(CustomPropertyMap parent, CssEnvironment environment, CustomPropertyRegistry registry, StyleComputer? computer, bool ownMap)
    {
        _ownMap = ownMap;
        _built = null;
        _entries.Clear();
        _entryPoolUsed = 0;
        _stack.Clear();
        _parent = parent;
        _environment = environment;
        _registry = registry;
        _computer = computer;
        _depth = 0;
        _elementBudget = MaxTokensPerElement;
        UsedEnvironment = false;
        AttributeReads = 0;
        _urlDepth = 0;
        _tainted = false;
    }

    /// <summary>登记本元素上胜出的自定义属性声明（值为 <see cref="CustomPropertyValue"/> 或全局关键字）。</summary>
    public void Declare(string name, CssValue value)
    {
        // 条目只在当前元素内使用：从池中取（Begin 时全部归还），避免每个元素每条声明分配一次
        Entry e;
        if (_entryPoolUsed < _entryPool.Count) e = _entryPool[_entryPoolUsed];
        else _entryPool.Add(e = new Entry());
        _entryPoolUsed++;
        e.Declared = value;
        e.State = State.Unresolved;
        e.InCycle = false;
        e.Result = null;
        _entries[name] = e;
    }

    readonly List<Entry> _entryPool = new();
    int _entryPoolUsed;

    public bool HasDeclarations => _entries.Count > 0;

    /// <summary>
    /// 本元素查找 <c>var()</c> 的来源映射。<see cref="NeedsMap"/> 为 false 时（本元素没有自定义属性声明，也不需要重置不继承的属性），
    /// 替换结果只取决于这个映射（与注册表）以及是否用到 env()。
    /// </summary>
    public CustomPropertyMap Source => _parent;

    CustomPropertyMap? _built;

    /// <summary>
    /// 本元素 var() 替换结果的缓存键（替换结果只取决于它与注册表）；null 表示不可缓存。
    /// 没有声明时是父元素的映射；有声明时是 <see cref="BuildMap"/> 构建的本元素映射：映射里正是本元素对每个名称的解析结果
    /// （已声明的取解析值，无效的被移除，不继承的已注册属性已重置），所以按它查找与按声明逐个解析相同。
    /// 映射构建之前（font-size / line-height 先于其他属性计算）、动画求值（<c>ownMap</c>）与用到 env() 时不可缓存。
    /// </summary>
    public CustomPropertyMap? CacheSource => UsedEnvironment ? null : !NeedsMap ? _parent : _ownMap ? null : _built;
    // 注：attr() 不使来源不可缓存——映射里已经是本元素解析后的值；直接含 attr() 的声明由调用方按 AttributeReads 判断不存入缓存

    /// <summary>
    /// 构建映射是否依赖当前元素的字体度量：只有带类型的已注册属性（语法不是 <c>*</c>）在本元素上声明时，
    /// 计算值才按当前字体大小换算长度（<see cref="Typed"/>）。不依赖时映射可以在 font-size 之前构建，
    /// font-size / line-height 中的 var() 替换因此也能按映射缓存（见 <see cref="CacheSource"/>）。
    /// </summary>
    public bool MapDependsOnFont
    {
        get
        {
            if (_registry.Count == 0) return false;
            foreach (var kv in _entries)
                if (_registry.TryGet(kv.Key, out var reg) && !reg.Syntax.IsUniversal) return true;
            return false;
        }
    }

    /// <summary>是否需要构建新映射：有声明，或父元素设置了不继承的已注册属性（本元素要重置它们）。</summary>
    public bool NeedsMap => _entries.Count > 0 || (!_ownMap && _parent.NonInheritedNames is not null);

    /// <summary>解析全部声明并得到本元素的映射（无差异时与父映射为同一实例）。</summary>
    public CustomPropertyMap BuildMap(Action<string>? onInvalid = null, CustomPropertyMap? previous = null)
    {
        if (!NeedsMap) return _parent;
        var children = ChildrenOf(_parent);
        // 同一父映射、同一组声明实例（兄弟元素命中同样的规则；同一元素重算）的结果相同：直接沿用，不再逐个解析。
        // 解析还取决于 env()、字体度量（带类型的已注册属性）与动画求值，这些情况不走捷径（见 RememberDeclarations 的条件）；
        // 需要报告无效声明（DevTools 记录）时也完整解析。未解析的声明在后续 var() 查找时按需解析，结果相同。
        bool shortcut = !_ownMap && onInvalid is null && !MapDependsOnFont;
        int declHash = shortcut ? ChildMaps.HashDeclarations(_entries) : 0;
        if (shortcut && children.FindByDeclarations(_entries, declHash) is { } known) return _built = known;
        int reads = AttributeReads;

        // 差异先写进复用的字典：多数情况下会命中已有的映射（Create 会复制它）
        var changes = _changes;
        changes.Clear();
        List<string>? nonInherited = null;
        _nonInherited.Clear();
        foreach (var kv in _entries)
        {
            var e = kv.Value;
            _registry.TryGet(kv.Key, out var reg);
            var v = Resolve(kv.Key, e);
            if (e.Declared is CssWideKeywordValue && reg is null)
            {
                // initial → guaranteed-invalid；inherit / unset（自定义属性可继承）与父值相同，无需记录
                if (((CssWideKeywordValue)e.Declared).Keyword == Values.CssWideKeyword.Initial && _parent.TryGetValue(kv.Key, out _)) changes[kv.Key] = null;
                continue;
            }
            if (v is null && e.Declared is not CssWideKeywordValue) onInvalid?.Invoke(kv.Key);
            if (reg is not null && !reg.Inherits && !ReferenceEquals(v, reg.InitialValue)) (nonInherited ??= _nonInherited).Add(kv.Key);
            if (v is null)
            {
                if (_parent.TryGetValue(kv.Key, out _)) changes[kv.Key] = null;
                continue;
            }
            if (_parent.TryGetValue(kv.Key, out var pv) && ReferenceEquals(pv, v)) continue;
            changes[kv.Key] = v;
        }
        // 父元素设置的不继承属性：本元素没有声明时回到初始值
        if (!_ownMap && _parent.NonInheritedNames is { } parentNames)
        {
            foreach (var name in parentNames)
            {
                if (_entries.ContainsKey(name) || !_registry.TryGet(name, out var reg)) continue;
                changes[name] = reg.InitialValue;
            }
        }
        CustomPropertyMap map;
        if (changes.Count == 0 && nonInherited is null)
        {
            map = _parent;
        }
        else
        {
            // 优先复用元素上一次的映射（即使父映射下不同子映射数量超过缓存容量，也能 0 分配保引用身份，避免破坏后代缓存）。
            if (previous is not null && previous.Matches(_parent, changes, nonInherited))
            {
                map = previous;
            }
            else
            {
                map = children.Find(_parent, changes, nonInherited)!;
                if (map is null)
                {
                    map = CustomPropertyMap.Create(_parent, changes, nonInherited?.ToArray());
                    children.Add(map, changes);
                }
            }
        }
        // 用到 attr() 的声明集合因元素而异：不按声明实例记忆
        if (shortcut && !UsedEnvironment && AttributeReads == reads) children.RememberDeclarations(_entries, declHash, map);
        return _built = map;
    }

    ChildMaps ChildrenOf(CustomPropertyMap parent)
    {
        if (!_childMaps.TryGetValue(parent, out var children))
        {
            children = new ChildMaps();
            _childMaps.Add(parent, children);
        }
        return children;
    }

    /// <summary>丢弃映射缓存（样式表重新编译、注册表可能变化时）。</summary>
    public void ResetMapCache() => _childMaps = new();

    readonly Dictionary<string, CustomPropertyValue?> _changes = new(StringComparer.Ordinal);
    readonly List<string> _nonInherited = new();

    // 每个父映射最近构造的子映射（按父映射弱引用；父映射不再使用时随之回收）
    System.Runtime.CompilerServices.ConditionalWeakTable<CustomPropertyMap, ChildMaps> _childMaps = new();

    /// <summary>一个父映射上最近构造的若干子映射（16 组 × 4 路组相联 = 64 槽，O(1) 定位，防止 Tailwind 等多 --tw-* 场景抖动）。</summary>
    sealed class ChildMaps
    {
        const int Sets = 16;
        const int Ways = 4;
        const int Total = Sets * Ways;

        readonly CustomPropertyMap?[] _items = new CustomPropertyMap?[Total];
        readonly KeyValuePair<string, CssValue>[]?[] _declarations = new KeyValuePair<string, CssValue>[]?[Total];
        readonly int[] _declHashes = new int[Total];
        readonly CustomPropertyMap?[] _declared = new CustomPropertyMap?[Total];

        public static int HashDeclarations(Dictionary<string, Entry> entries)
        {
            // 顺序无关的异或哈希：遍历 Dictionary 顺序不影响结果
            int h = entries.Count * 16777619;
            foreach (var kv in entries)
                h ^= unchecked(kv.Key.GetHashCode(StringComparison.Ordinal) * 397 ^ System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(kv.Value.Declared));
            return h;
        }

        static int HashChanges(Dictionary<string, CustomPropertyValue?> changes)
        {
            int h = changes.Count * 16777619;
            foreach (var kv in changes)
                h ^= kv.Key.GetHashCode(StringComparison.Ordinal);
            return h;
        }

        public CustomPropertyMap? Find(CustomPropertyMap parent, Dictionary<string, CustomPropertyValue?> changes, IReadOnlyList<string>? names)
        {
            int start = (HashChanges(changes) & (Sets - 1)) * Ways;
            for (int i = 0; i < Ways; i++)
            {
                var m = _items[start + i];
                if (m is null) return null;
                if (!m.Matches(parent, changes, names)) continue;
                if (i > 0)
                {
                    for (int j = i; j > 0; j--) _items[start + j] = _items[start + j - 1];
                    _items[start] = m;
                }
                return m;
            }
            return null;
        }

        public void Add(CustomPropertyMap map, Dictionary<string, CustomPropertyValue?> changes)
        {
            int start = (HashChanges(changes) & (Sets - 1)) * Ways;
            for (int i = Ways - 1; i > 0; i--) _items[start + i] = _items[start + i - 1];
            _items[start] = map;
        }

        public CustomPropertyMap? FindByDeclarations(Dictionary<string, Entry> entries, int hash)
        {
            int start = (hash & (Sets - 1)) * Ways;
            nextWay:
            for (int i = 0; i < Ways; i++)
            {
                var d = _declarations[start + i];
                if (d is null) return null;
                if (_declHashes[start + i] != hash || d.Length != entries.Count) continue;
                for (int k = 0; k < d.Length; k++)
                {
                    if (!entries.TryGetValue(d[k].Key, out var e) || !ReferenceEquals(e.Declared, d[k].Value))
                        continue nextWay;
                }
                var hit = _declared[start + i];
                if (i > 0)
                {
                    for (int j = i; j > 0; j--)
                    {
                        _declarations[start + j] = _declarations[start + j - 1];
                        _declHashes[start + j] = _declHashes[start + j - 1];
                        _declared[start + j] = _declared[start + j - 1];
                    }
                    _declarations[start] = d;
                    _declHashes[start] = hash;
                    _declared[start] = hit;
                }
                return hit;
            }
            return null;
        }

        public void RememberDeclarations(Dictionary<string, Entry> entries, int hash, CustomPropertyMap map)
        {
            if (FindByDeclarations(entries, hash) is not null) return;
            int start = (hash & (Sets - 1)) * Ways;
            // 若组末将被驱逐且长度恰好一致，原地复用数组，避免反复分配
            var reused = _declarations[start + Ways - 1];
            var d = reused is not null && reused.Length == entries.Count
                ? reused
                : new KeyValuePair<string, CssValue>[entries.Count];
            int k = 0;
            foreach (var kv in entries) d[k++] = new KeyValuePair<string, CssValue>(kv.Key, kv.Value.Declared);
            for (int i = Ways - 1; i > 0; i--)
            {
                _declarations[start + i] = _declarations[start + i - 1];
                _declHashes[start + i] = _declHashes[start + i - 1];
                _declared[start + i] = _declared[start + i - 1];
            }
            _declarations[start] = d;
            _declHashes[start] = hash;
            _declared[start] = map;
        }
    }

    CustomPropertyValue? Resolve(string name, Entry e)
    {
        switch (e.State)
        {
            case State.Resolved:
                return e.Result;
            case State.InProgress:
            {
                // 循环：栈上从该属性到栈顶的所有属性都在循环中
                for (int i = _stack.Count - 1; i >= 0; i--)
                {
                    _stack[i].InCycle = true;
                    if (ReferenceEquals(_stack[i], e)) break;
                }
                return null;
            }
        }
        _registry.TryGet(name, out var reg);
        if (e.Declared is not CustomPropertyValue cv)
        {
            e.State = State.Resolved;
            var keyword = ((CssWideKeywordValue)e.Declared).Keyword;
            if (reg is not null)
            {
                // 已注册属性：initial 取初始值；unset / revert 类按是否继承
                bool inherit = keyword == Values.CssWideKeyword.Inherit || (keyword != Values.CssWideKeyword.Initial && reg.Inherits);
                e.Result = inherit ? ParentValue(name) : reg.InitialValue;
                return e.Result;
            }
            e.Result = keyword == Values.CssWideKeyword.Initial ? null
                : _parent.TryGetValue(name, out var inherited) ? inherited : null;
            return e.Result;
        }
        if (!cv.HasReferences)
        {
            e.State = State.Resolved;
            e.Result = reg is null || reg.Syntax.IsUniversal ? cv : Typed(cv, reg);
            return e.Result;
        }
        if (_depth >= MaxDepth) return null;
        e.State = State.InProgress;
        _stack.Add(e);
        _depth++;
        int budget = MaxTokens;
        // 自定义属性的值单独替换：外层所在的 url() 上下文不适用，attr-taint 按属性自身记录
        int urlDepth = _urlDepth;
        bool tainted = _tainted;
        _urlDepth = 0;
        _tainted = false;
        var list = Substitute(cv.Tokens, ref budget);
        bool selfTainted = _tainted;
        _urlDepth = urlDepth;
        _tainted = tainted;
        _depth--;
        _stack.RemoveAt(_stack.Count - 1);
        e.State = State.Resolved;
        e.Result = e.InCycle || list is null ? null : new CustomPropertyValue(list, hasReferences: false) { AttrTainted = selfTainted };
        if (reg is not null)
        {
            // 计算值时无效的已注册属性按 unset 处理：继承的取父值，不继承的取初始值
            e.Result = e.Result is null ? (reg.Inherits ? ParentValue(name) : reg.InitialValue)
                : reg.Syntax.IsUniversal ? e.Result : Typed(e.Result, reg);
        }
        return e.Result;
    }

    /// <summary>父元素上的值（父映射中没有时为初始值）。</summary>
    CustomPropertyValue? ParentValue(string name)
        => _parent.TryGetValue(name, out var v) ? v : _registry.TryGet(name, out var reg) ? reg.InitialValue : null;

    /// <summary>按注册的语法校验并计算；不符合时按 unset 处理。</summary>
    CustomPropertyValue? Typed(CustomPropertyValue v, RegisteredCustomProperty reg)
    {
        var ctx = _computer?.CurrentContext ?? new LengthContext(16, 16, _environment);
        var computed = reg.Syntax.Compute(v.Tokens, ctx);
        if (computed is null) return reg.Inherits ? ParentValue(reg.Name) : reg.InitialValue;
        return ReferenceEquals(computed, v.Tokens) ? v : new CustomPropertyValue(computed, hasReferences: false);
    }

    /// <summary>查找 <c>var(--name)</c> 的值：本元素声明的先解析，否则取继承来的映射。</summary>
    CustomPropertyValue? Lookup(string name)
    {
        if (_entries.TryGetValue(name, out var e)) return Resolve(name, e);
        // 不继承的已注册属性：本元素没有声明时为初始值
        if (_registry.TryGet(name, out var reg) && !reg.Inherits && !_ownMap) return reg.InitialValue;
        return _parent.TryGetValue(name, out var v) ? v : reg?.InitialValue;
    }

    /// <summary>替换组件值列表中的全部 var()/env()；任何引用无效且无回退时返回 null（计算值时无效）。</summary>
    public IReadOnlyList<CssComponentValue>? Substitute(IReadOnlyList<CssComponentValue> list, ref int budget)
    {
        if (++_depth > MaxDepth)
        {
            _depth--;
            return null;
        }
        try
        {
            // 写时复制：不含任何 var()/env()/attr() 替换的子列表直接原样返回，避免每层函数参数都分配 List 与 CssFunction
            List<CssComponentValue>? result = null;
            for (int i = 0; i < list.Count; i++)
            {
                if (--budget < 0 || --_elementBudget < 0) return null;
                var c = list[i];
                switch (c)
                {
                    case CssFunction f when Values.PropertyParsers.IsReferenceFunction(f.Name):
                    {
                        result ??= CopyPrefix(list, i);
                        if (!SubstituteReference(f, result, ref budget)) return null;
                        break;
                    }
                    case CssFunction f:
                    {
                        bool url = Values.AttrFunction.IsUrlFunction(f.Name);
                        if (url) _urlDepth++;
                        var args = Substitute(f.Arguments, ref budget);
                        if (url) _urlDepth--;
                        if (args is null) return null;
                        if (ReferenceEquals(args, f.Arguments))
                        {
                            result?.Add(f);
                        }
                        else
                        {
                            result ??= CopyPrefix(list, i);
                            result.Add(new CssFunction(f.Name, args, f.Range, f.IsClosed));
                        }
                        break;
                    }
                    case CssSimpleBlock b:
                    {
                        var vals = Substitute(b.Values, ref budget);
                        if (vals is null) return null;
                        if (ReferenceEquals(vals, b.Values))
                        {
                            result?.Add(b);
                        }
                        else
                        {
                            result ??= CopyPrefix(list, i);
                            result.Add(new CssSimpleBlock(b.Open, vals, b.Range, b.IsClosed));
                        }
                        break;
                    }
                    default:
                        result?.Add(c);
                        break;
                }
            }
            return result ?? list;
        }
        finally
        {
            _depth--;
        }
    }

    static List<CssComponentValue> CopyPrefix(IReadOnlyList<CssComponentValue> list, int count)
    {
        var copy = new List<CssComponentValue>(list.Count);
        for (int i = 0; i < count; i++) copy.Add(list[i]);
        return copy;
    }

    bool SubstituteReference(CssFunction f, List<CssComponentValue> result, ref int budget)
    {
        if (Values.AttrFunction.IsAttr(f.Name)) return SubstituteAttr(f, result, ref budget);
        // 参数：名称 [, 回退]
        var args = f.Arguments;
        int i = 0;
        while (i < args.Count && args[i] is CssToken { Type: CssTokenType.Whitespace }) i++;
        if (i >= args.Count || args[i] is not CssToken { Type: CssTokenType.Ident } nameTok) return false;
        i++;
        while (i < args.Count && args[i] is CssToken { Type: CssTokenType.Whitespace }) i++;
        int fallbackStart = -1;
        if (i < args.Count)
        {
            if (args[i] is not CssToken { Type: CssTokenType.Comma }) return false;
            fallbackStart = i + 1;
        }
        bool isVar = Syntax.CssSerializer.EqualsIgnoreAsciiCase(f.Name, "var");
        if (isVar)
        {
            var v = Lookup(nameTok.Value);
            if (v is not null)
            {
                if (v.AttrTainted)
                {
                    // 引用了 attr() 结果的自定义属性同样不能进入 url()
                    if (_urlDepth > 0) return false;
                    _tainted = true;
                }
                // 依赖图包含回退中的引用（CSS Variables 1 §2.3）：回退未被使用也要参与循环检测
                if (fallbackStart >= 0 && _stack.Count > 0) VisitFallbackReferencesSlice(args, fallbackStart, 0);
                budget -= v.Weight;
                _elementBudget -= v.Weight;
                if (budget < 0 || _elementBudget < 0) return false;
                result.AddRange(v.Tokens);
                return true;
            }
        }
        else
        {
            UsedEnvironment = true;
            if (_environment.TryGetEnvironmentVariable(Syntax.CssSerializer.ToAsciiLower(nameTok.Value), out var px))
            {
                result.Add(CssToken.CreateDimension(px, "px"));
                return true;
            }
        }
        if (fallbackStart < 0) return false;
        var fallback = new List<CssComponentValue>(args.Count - fallbackStart);
        for (int k = fallbackStart; k < args.Count; k++) fallback.Add(args[k]);
        Trim(fallback);
        var sub = Substitute(fallback, ref budget);
        if (sub is null) return false;
        result.AddRange(sub);
        return true;
    }

    void VisitFallbackReferencesSlice(IReadOnlyList<CssComponentValue> args, int start, int depth)
    {
        if (depth > MaxDepth) return;
        for (int i = start; i < args.Count; i++)
        {
            var c = args[i];
            if (c is CssFunction fn)
            {
                if (Syntax.CssSerializer.EqualsIgnoreAsciiCase(fn.Name, "var"))
                {
                    int j = 0;
                    var a = fn.Arguments;
                    while (j < a.Count && a[j] is CssToken { Type: CssTokenType.Whitespace }) j++;
                    if (j < a.Count && a[j] is CssToken { Type: CssTokenType.Ident } tok)
                        Lookup(tok.Value);
                }
                VisitFallbackReferencesSlice(fn.Arguments, 0, depth + 1);
            }
            else if (c is CssSimpleBlock blk)
            {
                VisitFallbackReferencesSlice(blk.Values, 0, depth + 1);
            }
        }
    }

    /// <summary>
    /// <c>attr()</c>（CSS Values 5 §7.7）：取正在计算的元素（伪元素取原始元素）的属性，按类型转换后替换；
    /// 缺失或类型不符时用回退值（没有回退：无类型为空串，有类型则替换失败）。位于 url() 等之内时失败（attr-taint）。
    /// </summary>
    bool SubstituteAttr(CssFunction f, List<CssComponentValue> result, ref int budget)
    {
        if (_urlDepth > 0 || !Values.AttrFunction.TryParse(f.Arguments, out var attr)) return false;
        _tainted = true;
        string? value = null;
        if (_computer?.Element is { } element)
        {
            AttributeReads++;
            _computer.UsedElement = true;
            value = element.GetAttribute(attr.Name);
        }
        var sub = attr.Substitute(value);
        if (sub is not null)
        {
            budget -= sub.Count;
            _elementBudget -= sub.Count;
            if (budget < 0 || _elementBudget < 0) return false;
            result.AddRange(sub);
            return true;
        }
        if (attr.FallbackStart < 0)
        {
            if (attr.HasType) return false;
            result.Add(CssToken.CreateString(string.Empty));
            return true;
        }
        var fallback = new List<CssComponentValue>();
        for (int k = attr.FallbackStart; k < f.Arguments.Count; k++) fallback.Add(f.Arguments[k]);
        Trim(fallback);
        var subFallback = Substitute(fallback, ref budget);
        if (subFallback is null) return false;
        result.AddRange(subFallback);
        return true;
    }

    static void Trim(List<CssComponentValue> list)
    {
        while (list.Count > 0 && list[list.Count - 1] is CssToken { Type: CssTokenType.Whitespace }) list.RemoveAt(list.Count - 1);
        int n = 0;
        while (n < list.Count && list[n] is CssToken { Type: CssTokenType.Whitespace }) n++;
        if (n > 0) list.RemoveRange(0, n);
    }
}
