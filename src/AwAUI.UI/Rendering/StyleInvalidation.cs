using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using AwAUI.Css.Syntax;

namespace AwAUI.UI;

// 非主体键变化的传播范围，按包含关系排列。同一个键出现在多条规则时取最大范围。
// NextSibling 包含本子树和下一个元素本身，Siblings 包含同级所有元素及其子树。
internal enum RestyleScope : byte { Self, Subtree, NextSibling, Siblings }

/// <summary>
/// 样式失效的特征集（浏览器「invalidation set」的简化版）：扫描全部样式表的选择器，记录哪些 class / id / 属性 / 伪状态
/// 出现在<b>非主体</b>的复合选择器里（祖先或兄弟位置）。某个元素的这些输入变化时，后代（或兄弟）的匹配结果才可能改变；
/// 其余变化只需要重算元素自身。
/// <para>
/// 例：样式表只有 <c>button:hover {}</c> 时，悬停只重算按钮自身；有 <c>.card:hover .title {}</c> 时，
/// <c>.card</c> 上的悬停变化重算整个子树。逻辑伪类（<c>:is() :not() :where()</c>）与 <c>:nth-child(of …)</c> 的参数中非主体的部分、
/// 嵌套规则的父选择器（<c>&amp;</c>）以及 <c>::part()</c> 的宿主部分一律按非主体处理（保守）。
/// </para>
/// </summary>
internal sealed class StyleInvalidation
{
    readonly Dictionary<string, RestyleScope> _deepClasses = new(StringComparer.Ordinal);
    readonly Dictionary<string, RestyleScope> _deepIds = new(StringComparer.Ordinal);
    readonly Dictionary<string, RestyleScope> _deepAttributes = new(StringComparer.Ordinal);

    /// <summary>出现在非主体位置的伪状态。</summary>
    public PseudoStates DeepStates { get; private set; }

    /// <summary>样式表用到了兄弟组合器（<c>+</c> / <c>~</c>）。</summary>
    public bool HasSiblingCombinator { get; private set; }

    // 仅顶层、末端的一个 + 可以只更新下一个元素。~、嵌套组合以及依赖过滤序号的规则保留整组失效。
    internal bool OnlyAdjacentSibling { get; private set; }
    internal bool HasRelationalNthFilter { get; private set; }

    /// <summary>样式表用到了依赖兄弟位置的伪类（<c>:first-child</c>、<c>:nth-*</c> ...）。</summary>
    public bool HasStructuralPseudo { get; private set; }

    /// <summary>文本和子元素变化可能改变 :empty 及依赖它的其他元素。</summary>
    internal RestyleScope EmptyScope { get; private set; }

    /// <summary>样式表用到了 <c>:empty</c>。</summary>
    public bool UsesEmpty { get; private set; }

    /// <summary>样式表用到了表单 / 文档状态伪类（<c>:required :invalid :read-write :open</c> ...，见 <see cref="StatePseudoClasses"/>）。</summary>
    public bool UsesStatePseudoClasses { get; private set; }

    /// <summary>表单 / 文档状态伪类在非主体位置的最大传播范围。</summary>
    internal RestyleScope StateScope { get; private set; }

    /// <summary><c>:has()</c> 的失效特征（来自 <see cref="StyleEngine.HasInvalidation"/>）。</summary>
    public HasInvalidationSet Has { get; private set; } = HasInvalidationSet.Empty;

    /// <summary>
    /// 带 <c>content</c> 声明的 <c>::before / ::after</c> 规则的主体键（见 <see cref="MayGenerateContent"/>）：
    /// 只有可能匹配这些规则的元素才需要解析伪元素样式。
    /// </summary>
    readonly HashSet<string> _generatedClasses = new(StringComparer.Ordinal);
    readonly HashSet<string> _generatedIds = new(StringComparer.Ordinal);
    readonly HashSet<string> _generatedTags = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _generatedAttributes = new(StringComparer.OrdinalIgnoreCase);
    // 精确等值属性选择器（如 Shadcn 的 [data-slot=input-otp-slot]::after）按「属性名 → 候选值集合」索引，
    // 避免带同名属性的其他组件（如所有 data-slot="..." 元素）误触发 ::before / ::after 完整级联与变量失效退化。
    readonly Dictionary<string, HashSet<string>> _generatedExactAttributes = new(StringComparer.OrdinalIgnoreCase);
    ulong _generatedAttrFilter;
    ulong _generatedExactAttrFilter;
    (string Name, ulong NameBit)[] _generatedAttrList = Array.Empty<(string, ulong)>();
    (string Name, ulong NameBit, HashSet<string> Values)[] _generatedExactAttrList = Array.Empty<(string, ulong, HashSet<string>)>();
    const int GenClassCacheSize = 128;
    struct GenClassCacheSlot
    {
        public string[]? Key;
        public bool Hit;
    }
    GenClassCacheSlot[]? _generatedClassCache;
    bool _generatedUniversal;

    /// <summary>样式表中有可能生成 <c>::before / ::after</c> 盒的规则。</summary>
    public bool UsesGeneratedContent { get; private set; }

    /// <summary>样式表中有带 <c>content</c> 的 <c>::marker</c> 规则（没有时 <c>list-style-type: none</c> 的列表项一定没有标记）。</summary>
    public bool UsesMarkerContent { get; private set; }

    /// <summary>样式表中有 <c>::placeholder</c> 规则（输入框的占位文本按它着色）。</summary>
    public bool UsesPlaceholder { get; private set; }

    /// <summary>样式表中有 <c>::selection</c> 规则（输入框的选区高亮按它着色）。</summary>
    public bool UsesSelection { get; private set; }

    /// <summary>样式表中有 <c>::first-line</c> 规则（开启行内格式化时，块容器的首行按它排版，RenderPipeline.FirstLine.cs）。</summary>
    public bool UsesFirstLine { get; private set; }

    /// <summary>样式表中存在引用 <c>style</c> 属性的属性选择器（如 <c>[style*="color"]</c>）。</summary>
    public bool UsesStyleAttribute { get; private set; }

    /// <summary>样式表中有 <c>::first-letter</c> 规则。</summary>
    public bool UsesFirstLetter { get; private set; }

    internal RestyleScope ClassScope(string name) => _deepClasses.GetValueOrDefault(name);

    internal RestyleScope IdScope(string? id) => id is null ? RestyleScope.Self : _deepIds.GetValueOrDefault(id);

    internal RestyleScope AttributeScope(string name) => _deepAttributes.GetValueOrDefault(name.ToLowerInvariant());

    static void RecordScope(Dictionary<string, RestyleScope> keys, string key, RestyleScope scope)
    {
        if (scope != RestyleScope.Self && scope > keys.GetValueOrDefault(key)) keys[key] = scope;
    }

    /// <summary>
    /// 声明中 <c>attr()</c> 引用的属性名（小写）：这些属性（含 <c>value</c> 等反射为属性的字段）变化时元素自身要重算样式。
    /// 普通属性的变化本来就会让元素重算；反射字段（输入框的值等）只有在这里登记了才需要。
    /// </summary>
    readonly HashSet<string> _attrFunctionNames = new(StringComparer.Ordinal);

    public bool IsAttrFunctionName(string name) => _attrFunctionNames.Count > 0 && _attrFunctionNames.Contains(name.ToLowerInvariant());

    void CollectAttrNames(IReadOnlyList<CssDeclaration> declarations)
    {
        foreach (var d in declarations)
        {
            if (d.ValueText.IndexOf("attr(", StringComparison.OrdinalIgnoreCase) < 0) continue;
            CollectAttrNames(d.Value, 0);
        }
    }

    void CollectAttrNames(IReadOnlyList<CssComponentValue> values, int depth)
    {
        if (depth > 64) return;
        foreach (var v in values)
        {
            switch (v)
            {
                case CssFunction f:
                    if (f.Name.Equals("attr", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var a in f.Arguments)
                        {
                            if (a is CssToken { Type: CssTokenType.Whitespace }) continue;
                            if (a is CssToken { Type: CssTokenType.Ident } name) _attrFunctionNames.Add(name.Value.ToLowerInvariant());
                            break;
                        }
                    }
                    CollectAttrNames(f.Arguments, depth + 1);
                    break;
                case CssSimpleBlock b:
                    CollectAttrNames(b.Values, depth + 1);
                    break;
            }
        }
    }

    public void Rebuild(StyleEngine engine)
    {
        UsesStyleAttribute = false;
        _deepClasses.Clear();
        _deepIds.Clear();
        _deepAttributes.Clear();
        _attrFunctionNames.Clear();
        _generatedClasses.Clear();
        _generatedIds.Clear();
        _generatedTags.Clear();
        _generatedAttributes.Clear();
        _generatedExactAttributes.Clear();
        _generatedAttrFilter = 0;
        _generatedExactAttrFilter = 0;
        _generatedAttrList = Array.Empty<(string, ulong)>();
        _generatedExactAttrList = Array.Empty<(string, ulong, HashSet<string>)>();
        if (_generatedClassCache is not null) Array.Clear(_generatedClassCache);
        _generatedUniversal = false;
        DeepStates = PseudoStates.None;
        HasSiblingCombinator = HasStructuralPseudo = UsesEmpty = HasRelationalNthFilter = false;
        EmptyScope = StateScope = RestyleScope.Self;
        OnlyAdjacentSibling = true;
        UsesStatePseudoClasses = UsesGeneratedContent = UsesPlaceholder = UsesSelection = UsesMarkerContent = UsesFirstLine = UsesFirstLetter = false;
        _outerHasRules?.Clear();
        _structureRules.Clear();
        _structureRuleSet.Clear();
        _unconstrainedStructureShallow = _unconstrainedStructureDeep = false;
        Has = engine.HasInvalidation;
        HasAmbiguousAnchor = Has.HasExternalDependency;
        ClearStateKeys();
        foreach (var cs in engine.StyleSheets)
        {
            foreach (var rule in cs.Sheet.EnumerateRules())
            {
                if (rule is CssStyleRule style && style.Selectors is { } list)
                {
                    CollectList(list, RestyleScope.Self, depth: 0);
                    CollectStructureRules(list, forceDeep: false, depth: 0);
                    CollectPseudoElements(list, DeclaresContent(style));
                    CollectStateKeys(list, forceDeep: false, forceSibling: false, depth: 0);
                    CollectAttrNames(style.Declarations);
                }
                else if (rule is CssNestedDeclarationsRule nested)
                {
                    CollectAttrNames(nested.Declarations);
                }
                else if (rule is CssScopeRule scope)
                {
                    // @scope 的 start / end 决定后代是否在作用域内：其中的 class / id / 属性 / 状态变化影响整棵子树
                    if (scope.Start is { } start)
                    {
                        CollectList(start, RestyleScope.Subtree, depth: 0);
                        CollectStructureRules(start, forceDeep: true, depth: 0);
                        CollectStateKeys(start, forceDeep: true, forceSibling: false, depth: 0);
                    }
                    if (scope.End is { } end)
                    {
                        CollectList(end, RestyleScope.Subtree, depth: 0);
                        CollectStructureRules(end, forceDeep: true, depth: 0);
                        CollectStateKeys(end, forceDeep: true, forceSibling: false, depth: 0);
                    }
                }
            }
        }
        if (_generatedAttributes.Count > 0)
        {
            var list = new (string Name, ulong NameBit)[_generatedAttributes.Count];
            int idx = 0;
            ulong mask = 0;
            foreach (var name in _generatedAttributes)
            {
                ulong bit = StyleElement.AttributeNameBit(name);
                mask |= bit;
                list[idx++] = (name, bit);
            }
            _generatedAttrList = list;
            _generatedAttrFilter = mask;
        }
        if (_generatedExactAttributes.Count > 0)
        {
            var list = new (string Name, ulong NameBit, HashSet<string> Values)[_generatedExactAttributes.Count];
            int idx = 0;
            ulong mask = 0;
            foreach (var kv in _generatedExactAttributes)
            {
                ulong bit = StyleElement.AttributeNameBit(kv.Key);
                mask |= bit;
                list[idx++] = (kv.Key, bit, kv.Value);
            }
            _generatedExactAttrList = list;
            _generatedExactAttrFilter = mask;
        }
    }

    // ---------------- 伪状态的失效键（自身 / 后代子树 / 兄弟） ----------------
    //
    // 元素的伪状态（:hover、:active ...）变化只会改变「针对该元素求值、且含该状态」的复合选择器的结果，
    // 而这样的复合选择器要求元素同时满足它的其余简单选择器。所以对每个状态分别记录「全部位置 / 后代祖先位置 / 兄弟左侧位置」
    // 的必要键（id > class > 类型 > :is()/:where() > 属性 > &）：元素不具备任何一个键时，状态变化不影响对应范围，不必重算。
    // 没有键的复合选择器（:hover、*:hover、:not(...):hover、伪元素之后的状态）记为通配。

    const int StateBitCount = 9;
    readonly StateKeyTable _selfStates = new();
    readonly StateKeyTable _deepStates = new();
    readonly StateKeyTable _siblingStates = new();
    readonly List<(byte Kind, string Value)> _keyScratch = new();

    sealed class StateKeySet
    {
        public readonly HashSet<string> Ids = new(StringComparer.Ordinal);
        public readonly HashSet<string> Classes = new(StringComparer.Ordinal);
        public readonly HashSet<string> Tags = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Attributes = new(StringComparer.OrdinalIgnoreCase);

        public void Clear()
        {
            Ids.Clear();
            Classes.Clear();
            Tags.Clear();
            Attributes.Clear();
        }

        public bool Matches(Element e)
        {
            if (Ids.Count > 0 && e.Id is { } id && Ids.Contains(id)) return true;
            if (Tags.Count > 0 && Tags.Contains(e.Tag)) return true;
            if (Classes.Count > 0)
            {
                var classes = e.Classes;
                for (int i = 0; i < classes.Count; i++)
                    if (Classes.Contains(classes[i])) return true;
            }
            if (Attributes.Count > 0)
            {
                foreach (var attr in Attributes)
                    if (e.GetAttribute(attr) is not null) return true;
            }
            return false;
        }
    }

    sealed class StateKeyTable
    {
        readonly StateKeySet?[] _keys = new StateKeySet?[StateBitCount];
        public PseudoStates Used;
        public PseudoStates Universal;

        public void Clear()
        {
            Used = Universal = PseudoStates.None;
            foreach (var set in _keys) set?.Clear();
        }

        public void MarkAllUniversal()
        {
            Used = Universal = (PseudoStates)((1 << StateBitCount) - 1);
        }

        public void MarkUniversal(PseudoStates states)
        {
            Used |= states;
            Universal |= states;
        }

        public void AddKeys(PseudoStates states, List<(byte Kind, string Value)> keys)
        {
            Used |= states;
            for (int bit = 0; bit < StateBitCount; bit++)
            {
                if (((int)states & (1 << bit)) == 0) continue;
                var set = _keys[bit] ??= new StateKeySet();
                for (int i = 0; i < keys.Count; i++)
                {
                    var (kind, value) = keys[i];
                    if (kind == 0) set.Ids.Add(value);
                    else if (kind == 1) set.Classes.Add(value);
                    else if (kind == 2) set.Tags.Add(value);
                    else set.Attributes.Add(value);
                }
            }
        }

        public bool Matches(Element element, PseudoStates changed)
        {
            changed &= Used;
            if (changed == PseudoStates.None) return false;
            if ((changed & Universal) != 0) return true;
            for (int bit = 0; bit < StateBitCount; bit++)
            {
                if (((int)changed & (1 << bit)) == 0) continue;
                if (_keys[bit] is { } set && set.Matches(element)) return true;
            }
            return false;
        }
    }

    void ClearStateKeys()
    {
        _selfStates.Clear();
        _deepStates.Clear();
        _siblingStates.Clear();
    }

    /// <summary>
    /// 元素的伪状态变化（<paramref name="changed"/> 为变化的位）是否可能改变它自身的匹配结果。
    /// 样式表没有引用这些状态，或引用它们的复合选择器都要求元素不具备的 id / class / 类型 / 属性时返回 false。
    /// </summary>
    public bool StateChangeAffectsSelf(Element element, PseudoStates changed) => _selfStates.Matches(element, changed);

    /// <summary>元素的伪状态变化是否可能改变其后代子树的匹配结果（该元素需满足对应非主体复合选择器的必要键）。</summary>
    public bool StateChangeAffectsDeep(Element element, PseudoStates changed) => _deepStates.Matches(element, changed);

    /// <summary>元素的伪状态变化是否可能改变其后续兄弟（及兄弟子树）的匹配结果（仅当该状态出现在兄弟组合器左侧且元素满足必要键）。</summary>
    public bool StateChangeAffectsSibling(Element element, PseudoStates changed) => _siblingStates.Matches(element, changed);

    void CollectStateKeys(SelectorList list, bool forceDeep, bool forceSibling, int depth)
    {
        if (depth > 64)
        {
            _selfStates.MarkAllUniversal();
            _deepStates.MarkAllUniversal();
            _siblingStates.MarkAllUniversal();
            return;
        }
        foreach (var complex in list.Selectors)
        {
            var compounds = complex.Compounds;
            var combinators = complex.Combinators;
            for (int i = 0; i < compounds.Count; i++)
            {
                var compound = compounds[i];
                bool isSubject = i == compounds.Count - 1;
                bool isPart = compound.PseudoElement?.PseudoElement == PseudoElementKind.Part;
                bool nextIsSibling = !isSubject && combinators[i] is Combinator.NextSibling or Combinator.SubsequentSibling;
                bool descendantDeep = forceDeep || (!isSubject && !nextIsSibling) || isPart;
                bool siblingDeep = forceSibling || nextIsSibling;

                var states = PseudoStates.None;
                foreach (var simple in compound.Selectors)
                {
                    switch (simple)
                    {
                        case PseudoClassSelector pc:
                            states |= MapState(pc.PseudoClass);
                            break;
                        case LogicalSelector logical:
                            CollectStateKeys(logical.Arguments, descendantDeep, siblingDeep, depth + 1);
                            break;
                        case NthSelector { Of: { } of }:
                            CollectStateKeys(of, descendantDeep, forceSibling: true, depth + 1);
                            break;
                        case HasSelector has:
                            CollectStateKeys(has.Arguments, forceDeep: false, forceSibling: false, depth + 1);
                            break;
                        case HostFunctionSelector host:
                            CollectStateKeys(host.Argument, descendantDeep, siblingDeep, depth + 1);
                            break;
                        case NestingSelector { Parent: { } parent } when descendantDeep || siblingDeep:
                            // 父规则自身的主题位置已作为普通规则收集；嵌套在非主体位置时（如 .card:hover { & .title }）必须把父选择器也按非主体收集
                            CollectStateKeys(parent, descendantDeep, siblingDeep, depth + 1);
                            break;
                    }
                }
                // 伪元素之后的状态（::part(x):hover 等）作用于另一个元素：按通配处理
                foreach (var simple in compound.PseudoElementStates)
                {
                    if (simple is PseudoClassSelector pc && MapState(pc.PseudoClass) is var s && s != PseudoStates.None)
                    {
                        _selfStates.MarkUniversal(s);
                        if (descendantDeep) _deepStates.MarkUniversal(s);
                        if (siblingDeep) _siblingStates.MarkUniversal(s);
                    }
                }
                if (states == PseudoStates.None) continue;
                _keyScratch.Clear();
                if (!TryCollectCompoundKeys(compound, _keyScratch, depth))
                {
                    _selfStates.MarkUniversal(states);
                    if (descendantDeep) _deepStates.MarkUniversal(states);
                    if (siblingDeep) _siblingStates.MarkUniversal(states);
                    continue;
                }
                _selfStates.AddKeys(states, _keyScratch);
                if (descendantDeep) _deepStates.AddKeys(states, _keyScratch);
                if (siblingDeep) _siblingStates.AddKeys(states, _keyScratch);
            }
        }
    }

    /// <summary>
    /// 复合选择器的必要键：元素要匹配它就必须具备其中至少一个（id &gt; class &gt; 类型 &gt; :is()/:where() &gt; 属性 &gt; &amp;）。
    /// <c>&amp;</c> 与 <c>:is() / :where()</c> 取参数选择器列表中每个主体复合选择器的键的并集。没有键时返回 false（按通配处理）。
    /// </summary>
    internal static bool TryCollectCompoundKeys(CompoundSelector compound, List<(byte Kind, string Value)> keys, int depth)
    {
        string? id = null, cls = null, tag = null, attr = null;
        NestingSelector? nesting = null;
        LogicalSelector? logical = null;
        foreach (var simple in compound.Selectors)
        {
            switch (simple)
            {
                case IdSelector i: id ??= i.Id; break;
                case ClassSelector c: cls ??= c.Name; break;
                case TypeSelector t: tag ??= t.Name; break;
                case AttributeSelector a: attr ??= a.Name; break;
                case NestingSelector n: nesting ??= n; break;
                case LogicalSelector { LogicalKind: LogicalKind.Is or LogicalKind.Where } l:
                    logical ??= l;
                    break;
            }
        }
        if (id is not null) { keys.Add((0, id)); return true; }
        if (cls is not null) { keys.Add((1, cls)); return true; }
        if (tag is not null) { keys.Add((2, tag)); return true; }
        if (logical is not null && depth <= 32)
        {
            int start = keys.Count;
            if (TryCollectSelectorListSubjectKeys(logical.Arguments, keys, depth + 1)) return true;
            keys.RemoveRange(start, keys.Count - start);
        }
        if (attr is not null) { keys.Add((3, attr)); return true; }
        if (nesting?.Parent is not { } parent || depth > 32) return false;
        return TryCollectSelectorListSubjectKeys(parent, keys, depth + 1);
    }

    static bool TryCollectSelectorListSubjectKeys(SelectorList list, List<(byte Kind, string Value)> keys, int depth)
    {
        if (list.Selectors.Count == 0) return false;
        foreach (var complex in list.Selectors)
        {
            var compounds = complex.Compounds;
            if (compounds.Count == 0 || !TryCollectCompoundKeys(compounds[compounds.Count - 1], keys, depth)) return false;
        }
        return keys.Count > 0;
    }

    static bool DeclaresContent(CssStyleRule rule)
    {
        foreach (var d in rule.Declarations)
            if (string.Equals(d.Name, "content", StringComparison.Ordinal) || string.Equals(d.Name, "all", StringComparison.Ordinal)) return true;
        foreach (var c in rule.ChildRules)
            if (c is CssNestedDeclarationsRule nested)
                foreach (var d in nested.Declarations)
                    if (string.Equals(d.Name, "content", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>
    /// 记录主体带伪元素的规则：<c>::placeholder</c> / <c>::selection</c> 只记是否用到；带 <c>content</c> 的 <c>::before / ::after</c>
    /// 记录主体复合选择器中最有选择性的键（id &gt; class &gt; 属性 &gt; 类型），没有键时按通配。
    /// </summary>
    void CollectPseudoElements(SelectorList list, bool declaresContent)
    {
        foreach (var complex in list.Selectors)
        {
            var compounds = complex.Compounds;
            if (compounds.Count == 0) continue;
            var subject = compounds[compounds.Count - 1];
            var kind = subject.PseudoElement?.PseudoElement ?? PseudoElementKind.None;
            if (kind == PseudoElementKind.Placeholder) UsesPlaceholder = true;
            else if (kind == PseudoElementKind.Selection) UsesSelection = true;
            else if (kind == PseudoElementKind.Marker && declaresContent) UsesMarkerContent = true;
            else if (kind == PseudoElementKind.FirstLine) UsesFirstLine = true;
            else if (kind == PseudoElementKind.FirstLetter) UsesFirstLetter = true;
            if (!declaresContent || kind is not (PseudoElementKind.Before or PseudoElementKind.After)) continue;
            UsesGeneratedContent = true;
            string? id = null, cls = null, attr = null, exactAttrName = null, exactAttrValue = null, tag = null;
            foreach (var simple in subject.Selectors)
            {
                switch (simple)
                {
                    case IdSelector i: id ??= i.Id; break;
                    case ClassSelector c: cls ??= c.Name; break;
                    case AttributeSelector a:
                        if (a.Operator == AttributeOperator.Equals)
                        {
                            if (exactAttrName is null)
                            {
                                exactAttrName = a.Name;
                                exactAttrValue = a.Value ?? string.Empty;
                            }
                        }
                        else
                        {
                            attr ??= a.Name;
                        }
                        break;
                    case TypeSelector t: tag ??= t.Name; break;
                }
            }
            if (id is not null) _generatedIds.Add(id);
            else if (cls is not null) _generatedClasses.Add(cls);
            else if (exactAttrName is not null)
            {
                if (!_generatedExactAttributes.TryGetValue(exactAttrName, out var values))
                    _generatedExactAttributes[exactAttrName] = values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                values.Add(exactAttrValue!);
            }
            else if (attr is not null) _generatedAttributes.Add(attr);
            else if (tag is not null) _generatedTags.Add(tag);
            else
            {
                // 嵌套写法 .x { &::before { … } }（Tailwind v4 的 before:* / after:* 工具类）：键在父选择器或 :is() / :where() 的参数里
                _keyScratch.Clear();
                if (!TryCollectCompoundKeys(subject, _keyScratch, 0)) { _generatedUniversal = true; continue; }
                foreach (var (keyKind, value) in _keyScratch)
                    (keyKind switch { 0 => _generatedIds, 1 => _generatedClasses, 2 => _generatedTags, _ => _generatedAttributes }).Add(value);
            }
        }
    }

    /// <summary>
    /// 元素是否可能匹配某条带 <c>content</c> 的 <c>::before / ::after</c> 规则（保守：为 true 时还要解析伪元素样式才能确定）。
    /// <c>content</c> 不继承、初始值 normal（不生成盒），所以没有这样的规则匹配时伪元素一定不存在。
    /// </summary>
    public bool MayGenerateContent(Element e)
    {
        if (!UsesGeneratedContent || e.IsTextNode) return false;
        if (_generatedUniversal) return true;
        if (_generatedIds.Count > 0 && e.Id is { } id && _generatedIds.Contains(id)) return true;
        if (_generatedClasses.Count > 0)
        {
            var classes = e.ClassArray;
            if (classes.Length == 1)
            {
                if (_generatedClasses.Contains(classes[0])) return true;
            }
            else if (classes.Length > 1)
            {
                var table = _generatedClassCache ??= new GenClassCacheSlot[GenClassCacheSize];
                ref var slot = ref table[RuntimeHelpers.GetHashCode(classes) & (GenClassCacheSize - 1)];
                if (ReferenceEquals(slot.Key, classes))
                {
                    if (slot.Hit) return true;
                }
                else
                {
                    bool hit = false;
                    for (int i = 0; i < classes.Length; i++)
                    {
                        if (_generatedClasses.Contains(classes[i])) { hit = true; break; }
                    }
                    slot.Key = classes;
                    slot.Hit = hit;
                    if (hit) return true;
                }
            }
        }
        if (_generatedTags.Count > 0 && _generatedTags.Contains(e.Tag)) return true;
        ulong attrFilter = _generatedAttrFilter | _generatedExactAttrFilter;
        if (attrFilter != 0)
        {
            ulong elemFilter = e.AttributeNameFilter;
            if ((elemFilter & _generatedAttrFilter) != 0)
            {
                var attrs = _generatedAttrList;
                for (int i = 0; i < attrs.Length; i++)
                    if ((elemFilter & attrs[i].NameBit) != 0 && e.GetAttribute(attrs[i].Name) is not null) return true;
            }
            if ((elemFilter & _generatedExactAttrFilter) != 0)
            {
                var exact = _generatedExactAttrList;
                for (int i = 0; i < exact.Length; i++)
                    if ((elemFilter & exact[i].NameBit) != 0 && e.GetAttribute(exact[i].Name) is { } val && exact[i].Values.Contains(val)) return true;
            }
        }
        return false;
    }

    /// <summary>与状态伪类有关的属性：变化时状态伪类的结果可能改变。</summary>
    public static bool IsStateAttribute(string name) => name.ToLowerInvariant() switch
    {
        "required" or "readonly" or "disabled" or "open" or "href" or "checked" or "selected" or "indeterminate" or "aria-checked"
            or "contenteditable" or "value" => true,
        _ => false,
    };

    // ------------------------------------------------------------ :has()

    /// <summary>
    /// <c>:has()</c> 的失效：<paramref name="changed"/> 的选择器输入变化（或它被插入）时，可能把它当作 <c>:has()</c> 参数匹配的锚点
    /// 是它的祖先（后代形式），以及它和各祖先之前的兄弟（<c>+</c> / <c>~</c> 形式）。只重算其中求值过 <c>:has()</c>
    /// 的元素（<see cref="ComputedStyleFlags.DependsOnHas"/>）；<c>:has()</c> 位于非主体位置时连带锚点的子树。
    /// <paramref name="inclusive"/> 时从 <paramref name="changed"/> 自身开始（子节点被移除时传父元素：被移除者已不在树中），
    /// 此时它的全部子元素都按「之前的兄弟」处理。
    /// </summary>
    public void InvalidateHas(Element changed, bool inclusive)
    {
        var set = Has;
        if (!set.UsesHas) return;
        bool siblings = set.HasSiblingRelative;
        if (set.HasFilteredSiblingRanks)
        {
            // 过滤器的成员变化还会移动后续序号，锚点可能恰好就是变化元素或它之后的兄弟。
            for (var s = inclusive ? changed.NextElementSibling : changed; s is not null; s = s.NextElementSibling)
                MarkHasAnchor(s, set);
        }
        if (inclusive && siblings)
        {
            var ch = changed.Children;
            for (int i = 0; i < ch.Count; i++) MarkHasAnchor(ch[i], set);
        }
        Element? child = inclusive ? null : changed;
        for (var a = inclusive ? changed : changed.Parent; a is not null; child = a, a = a.Parent)
        {
            MarkHasAnchor(a, set);
            if (siblings && child is not null)
            {
                for (var s = child.PreviousElementSibling; s is not null; s = s.PreviousElementSibling)
                {
                    MarkHasAnchor(s, set);
                    if (set.OnlySimpleAdjacent) break;
                }
            }
        }
    }

    // 当 :has 位于主体左侧，依赖位在实际匹配主体上，不能用锚点本身是否带位来排除。
    // 保留锚点的必要键和离开它的第一个组合器。嵌套、作用域、过滤序号按保守路径处理。
    internal bool HasAmbiguousAnchor { get; private set; }
    enum AnchorEffect : byte { Subtree, NextSubtree, Siblings, Self }
    readonly record struct AnchorRule(CompoundFilter Key, AnchorEffect Effect)
    {
        public override string ToString() => nameof(AnchorRule);
    }
    List<AnchorRule>? _outerHasRules;

    void RecordAnchor(ComplexSelector complex, int i, bool forceDeep, int depth)
    {
        if (depth != 0 || forceDeep || i >= complex.Combinators.Count)
        {
            HasAmbiguousAnchor = true;
            return;
        }
        var first = complex.Combinators[i];
        var effect = first switch
        {
            Combinator.SubsequentSibling => AnchorEffect.Siblings,
            Combinator.NextSibling => i + 1 < complex.Combinators.Count
                && complex.Combinators[i + 1] is Combinator.NextSibling or Combinator.SubsequentSibling
                ? AnchorEffect.Siblings : AnchorEffect.NextSubtree,
            _ => AnchorEffect.Subtree
        };
        (_outerHasRules ??= new()).Add(new(AncestorKey(complex.Compounds[i]), effect));
    }

    static CompoundFilter AncestorKey(CompoundSelector compound)
    {
        var key = ExtractCompoundFilter(compound);
        // 反射属性可能不在普通属性字典中。无法用类、ID 或标签排除时按任意节点处理。
        return key.Kind is CompoundFilter.KindAttr or CompoundFilter.KindAttrEq ? default : key;
    }

    static void RestyleAnchorSubtree(Element anchor)
    {
        RenderBox.Get(anchor).RestyleSubtree = true;
        anchor.MarkDirty(ElementDirtyFlags.Style);
    }

    void MarkHasAnchor(Element e, HasInvalidationSet set)
    {
        if (e.IsTextNode || e.Render?.Style is not { } style) return;
        if ((style.Flags & ComputedStyleFlags.DependsOnHas) != 0)
        {
            e.MarkDirty(ElementDirtyFlags.Style);
            if (set.HasNonSubjectHas) RenderBox.Get(e).RestyleSubtree = true;
        }
        if (_outerHasRules is not { Count: > 0 } rules) return;
        foreach (var rule in rules)
        {
            if (!rule.Key.Matches(e)) continue;
            if (rule.Effect == AnchorEffect.Self) e.MarkDirty(ElementDirtyFlags.Style);
            else if (rule.Effect == AnchorEffect.Subtree) RestyleAnchorSubtree(e);
            else if (rule.Effect == AnchorEffect.NextSubtree)
            {
                if (e.NextElementSibling is { } next) RestyleAnchorSubtree(next);
            }
            else if (e.Parent is { } parent)
            {
                var box = RenderBox.Get(parent);
                box.RestyleChildren = box.RestyleChildSubtrees = true;
                parent.MarkDirty(ElementDirtyFlags.Style);
            }
        }
    }

    /// <summary>class 变化是否与 <c>:has()</c> 的参数有关。</summary>
    public bool HasRelevantClassChange(IReadOnlyList<string>? old, IReadOnlyList<string> now)
    {
        var set = Has;
        if (!set.UsesHas) return false;
        if (old is not null)
            for (int i = 0; i < old.Count; i++)
                if ((i >= now.Count || old[i] != now[i]) && set.IsRelevantClass(old[i]) && !Contains(now, old[i])) return true;
        for (int i = 0; i < now.Count; i++)
            if ((old is null || i >= old.Count || old[i] != now[i]) && set.IsRelevantClass(now[i])
                && (old is null || !Contains(old, now[i]))) return true;
        return false;

        static bool Contains(IReadOnlyList<string> classes, string name)
        {
            for (int i = 0; i < classes.Count; i++)
                if (classes[i] == name) return true;
            return false;
        }
    }

    void CollectList(SelectorList list, RestyleScope outer, int depth)
    {
        // 选择器解析器把函数式伪类的嵌套限制在 32 层；这里再设一道上限以防万一
        if (depth > 64) return;
        foreach (var complex in list.Selectors) Collect(complex, outer, depth);
    }

    void Collect(ComplexSelector complex, RestyleScope outer, int depth)
    {
        // 伪元素在独立的规则桶中求值，宿主自身的样式不一定记录了 DependsOnHas。
        if (complex.PseudoElement is not null && complex.ContainsHas)
            (_outerHasRules ??= new()).Add(new(AncestorKey(complex.Subject), AnchorEffect.Self));
        var compounds = complex.Compounds;
        for (int i = 0; i < compounds.Count; i++)
        {
            var compound = compounds[i];
            var scope = outer;
            if (i < complex.Combinators.Count)
            {
                var c = complex.Combinators[i];
                if (c is Combinator.NextSibling or Combinator.SubsequentSibling)
                {
                    HasSiblingCombinator = true;
                    bool adjacent = c == Combinator.NextSibling && i == complex.Combinators.Count - 1
                        && outer == RestyleScope.Self && depth == 0 && complex.Subject.PseudoElement is null;
                    if (!adjacent) OnlyAdjacentSibling = false;
                    scope = adjacent ? RestyleScope.NextSibling : RestyleScope.Siblings;
                }
                else if (scope == RestyleScope.Self) scope = RestyleScope.Subtree;
            }
            // x::part(name) 中 x 匹配的是部件的宿主（祖先）。
            if (compound.PseudoElement?.PseudoElement == PseudoElementKind.Part && scope == RestyleScope.Self)
                scope = RestyleScope.Subtree;
            foreach (var simple in compound.Selectors)
            {
                if (scope != RestyleScope.Self && simple is HasSelector)
                    RecordAnchor(complex, i, outer != RestyleScope.Self, depth);
                Add(simple, scope, depth);
            }
            foreach (var simple in compound.PseudoElementStates) Add(simple, scope, depth);
        }
    }

    void Add(SimpleSelector simple, RestyleScope scope, int depth)
    {
        switch (simple)
        {
            case ClassSelector c:
                RecordScope(_deepClasses, c.Name, scope);
                break;
            case IdSelector id:
                RecordScope(_deepIds, id.Id, scope);
                break;
            case AttributeSelector a:
                if (a.Name.Equals("style", StringComparison.OrdinalIgnoreCase)) UsesStyleAttribute = true;
                if (scope != RestyleScope.Self) RecordScope(_deepAttributes, a.Name.ToLowerInvariant(), scope);
                break;
            case PseudoClassSelector pc:
                var state = MapState(pc.PseudoClass);
                if (state != PseudoStates.None)
                {
                    if (scope != RestyleScope.Self) DeepStates |= state;
                }
                else if (pc.IsHookedState)
                {
                    // 表单 / 文档状态（:required :invalid :open ...）：由元素属性与值决定，不是结构伪类
                    UsesStatePseudoClasses = true;
                    if (scope > StateScope) StateScope = scope;
                }
                else if (pc.PseudoClass is not (PseudoClass.Root or PseudoClass.Scope or PseudoClass.Host))
                {
                    HasStructuralPseudo = true;
                    if (pc.PseudoClass == PseudoClass.Empty)
                    {
                        UsesEmpty = true;
                        if (scope > EmptyScope) EmptyScope = scope;
                    }
                }
                break;
            case NthSelector nth:
                HasStructuralPseudo = true;
                if (nth.Of is { } of)
                {
                    // of 的主体也决定其他兄弟的序号。收集它的 class、id 和属性供观察器标记整个兄弟组。
                    foreach (var filter in of.Selectors)
                        if (filter.ContainsHas) HasRelationalNthFilter = true;
                    OnlyAdjacentSibling = false;
                    CollectList(of, RestyleScope.Siblings, depth + 1);
                }
                break;
            case LogicalSelector logical:
                CollectList(logical.Arguments, scope, depth + 1);
                break;
            case DirSelector or LangSelector:
                // 语言与方向由祖先继承，即使位于主体也影响它的子树。
                RecordScope(_deepAttributes, simple is DirSelector ? "dir" : "lang",
                    scope == RestyleScope.Self ? RestyleScope.Subtree : scope);
                break;
            case NestingSelector nesting:
                // & 代表父规则的选择器：它整体位于嵌套选择器的祖先/复合位置，保守地全部按非主体处理
                if (nesting.Parent is { } parent)
                    CollectList(parent, scope == RestyleScope.Self ? RestyleScope.Subtree : scope, depth + 1);
                break;
        }
    }

    // ---------------- 兄弟组合器 / 结构伪类的精确结构失效 ----------------
    //
    // 容器子元素增删改序时，仅重算可能受兄弟组合器（+ / ~）或结构伪类（:first-child / :nth-* / :last-child ...）
    // 影响的同级元素（以及仅在规则位于祖先位置时才波及子树），避免单个 .arc-btn ~ .arc-btn 或 .space-y-* 规则
    // 导致切页时重算侧边栏 / 顶栏整棵子树。

    readonly struct CompoundFilter : IEquatable<CompoundFilter>
    {
        public const byte KindAny = 0, KindClass = 1, KindId = 2, KindTag = 3, KindAttr = 4, KindAttrEq = 5;
        public readonly byte Kind;
        public readonly string? Name;
        public readonly string? Value;

        public CompoundFilter(byte kind, string? name, string? value = null)
        {
            Kind = kind;
            Name = name;
            Value = value;
        }

        public bool Matches(Element e)
        {
            switch (Kind)
            {
                case KindAny: return true;
                case KindClass:
                    var classes = e.Classes;
                    for (int i = 0; i < classes.Count; i++)
                        if (string.Equals(classes[i], Name, StringComparison.Ordinal)) return true;
                    return false;
                case KindId:
                    return string.Equals(e.Id, Name, StringComparison.Ordinal);
                case KindTag:
                    return string.Equals(e.Tag, Name, StringComparison.OrdinalIgnoreCase);
                case KindAttr:
                    return e.GetAttribute(Name!) is not null;
                case KindAttrEq:
                    return e.GetAttribute(Name!) is { } v && string.Equals(v, Value, StringComparison.OrdinalIgnoreCase);
                default:
                    return true;
            }
        }

        public bool Equals(CompoundFilter o) =>
            Kind == o.Kind && string.Equals(Name, o.Name, StringComparison.Ordinal) && string.Equals(Value, o.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is CompoundFilter f && Equals(f);
        public override int GetHashCode() => HashCode.Combine(Kind, Name, Value);
    }

    readonly struct StructureRule : IEquatable<StructureRule>
    {
        public readonly CompoundFilter Parent;
        public readonly CompoundFilter Child;
        public readonly bool Deep;

        public StructureRule(CompoundFilter parent, CompoundFilter child, bool deep)
        {
            Parent = parent;
            Child = child;
            Deep = deep;
        }

        public bool Equals(StructureRule o) => Deep == o.Deep && Parent.Equals(o.Parent) && Child.Equals(o.Child);
        public override bool Equals(object? obj) => obj is StructureRule r && Equals(r);
        public override int GetHashCode() => HashCode.Combine(Parent, Child, Deep);
    }

    readonly List<StructureRule> _structureRules = new();
    readonly HashSet<StructureRule> _structureRuleSet = new();
    bool _unconstrainedStructureShallow;
    bool _unconstrainedStructureDeep;

    void AddStructureRule(CompoundFilter parent, CompoundFilter child, bool deep)
    {
        if (parent.Kind == CompoundFilter.KindAny && child.Kind == CompoundFilter.KindAny)
        {
            if (deep) _unconstrainedStructureDeep = true;
            else _unconstrainedStructureShallow = true;
            return;
        }
        var r = new StructureRule(parent, child, deep);
        if (_structureRuleSet.Add(r)) _structureRules.Add(r);
    }

    // 由右向左区分两种结构依赖。函数参数与外层主体在同一兄弟组时，把依赖交回
    // 外层复合选择器，用它的必要键筛选。越过子代或后代组合器后，结构变化发生在
    // 另一组，例如 .cell:nth-child(1 of .row:first-child > .cell) 还要监听 .row 的换序。
    bool CollectStructureRules(SelectorList list, bool forceDeep, int depth)
    {
        if (depth > 64)
        {
            AddStructureRule(default, default, true);
            return true;
        }
        bool sameGroup = false;
        foreach (var complex in list.Selectors)
        {
            var compounds = complex.Compounds;
            var combinators = complex.Combinators;
            bool ancestor = false;
            for (int i = compounds.Count - 1; i >= 0; i--)
            {
                if (i < combinators.Count && combinators[i] is Combinator.Child or Combinator.Descendant)
                    ancestor = true;
                var compound = compounds[i];
                bool structural = i > 0 && combinators[i - 1] is Combinator.NextSibling or Combinator.SubsequentSibling;
                foreach (var simple in compound.Selectors)
                {
                    switch (simple)
                    {
                        case PseudoClassSelector pc:
                            structural |= MapState(pc.PseudoClass) == PseudoStates.None && !pc.IsHookedState
                                && pc.PseudoClass is not (PseudoClass.Root or PseudoClass.Scope or PseudoClass.Host or PseudoClass.Empty);
                            break;
                        case NthSelector nth:
                            structural = true;
                            // 本组已有序号依赖，仍需递归登记过滤器中的其他祖先组。
                            if (nth.Of is { } of) CollectStructureRules(of, forceDeep, depth + 1);
                            break;
                        case LogicalSelector logical:
                            structural |= CollectStructureRules(logical.Arguments, forceDeep, depth + 1);
                            break;
                        case NestingSelector { Parent: { } parent }:
                            // & 可引用整条父规则，保留原有保守范围。
                            if (CollectStructureRules(parent, forceDeep: true, depth + 1))
                                AddStructureRule(default, default, true);
                            break;
                    }
                }
                if (!structural) continue;
                if (depth > 0 && !ancestor)
                {
                    sameGroup = true;
                    continue;
                }
                var childFilter = depth == 0 ? ExtractCompoundFilter(compound) : AncestorKey(compound);
                CompoundFilter parentFilter = default;
                int p = i - 1;
                while (p >= 0 && combinators[p] is Combinator.NextSibling or Combinator.SubsequentSibling) p--;
                if (p >= 0 && combinators[p] == Combinator.Child)
                    parentFilter = depth == 0 ? ExtractCompoundFilter(compounds[p]) : AncestorKey(compounds[p]);
                AddStructureRule(parentFilter, childFilter, forceDeep || ancestor || compound.PseudoElement?.PseudoElement == PseudoElementKind.Part);
            }
        }
        return sameGroup;
    }

    static CompoundFilter ExtractCompoundFilter(CompoundSelector compound)
    {
        string? id = null, cls = null, tag = null, attrName = null, attrVal = null;
        bool attrEq = false;
        foreach (var simple in compound.Selectors)
        {
            switch (simple)
            {
                case IdSelector i:
                    id ??= i.Id;
                    break;
                case ClassSelector c:
                    cls ??= c.Name;
                    break;
                case AttributeSelector a:
                    if (!attrEq)
                    {
                        if (a.Operator == AttributeOperator.Equals && a.Value is { Length: > 0 })
                        {
                            attrName = a.Name.ToLowerInvariant();
                            attrVal = a.Value;
                            attrEq = true;
                        }
                        else attrName ??= a.Name.ToLowerInvariant();
                    }
                    break;
                case TypeSelector t when t.Name != "*":
                    tag ??= t.Name;
                    break;
            }
        }
        if (id is not null) return new CompoundFilter(CompoundFilter.KindId, id);
        if (cls is not null) return new CompoundFilter(CompoundFilter.KindClass, cls);
        if (attrName is not null) return attrEq
            ? new CompoundFilter(CompoundFilter.KindAttrEq, attrName, attrVal)
            : new CompoundFilter(CompoundFilter.KindAttr, attrName);
        if (tag is not null) return new CompoundFilter(CompoundFilter.KindTag, tag);
        return default;
    }

    readonly List<StructureRule> _matchedStructureScratch = new();

    /// <summary>父元素子节点增删改序时，只对受兄弟组合器或结构伪类影响的同级元素（及必要时的子树）标脏。</summary>
    public void InvalidateStructure(Element parent)
    {
        // 过滤序号的同组锚点已在 InvalidateHas 中覆盖。新增第一个子元素还可能改变
        // 父元素在 :empty 过滤器中的成员资格，进而影响父元素之后的兄弟。
        if (Has.HasSiblingEmptyFilter)
        {
            for (var s = parent.NextElementSibling; s is not null; s = s.NextElementSibling) MarkHasAnchor(s, Has);
        }
        else if (Has.HasPositionalSibling && !Has.HasFilteredSiblingRanks)
        {
            var children = parent.Children;
            for (int i = 0; i < children.Count; i++) MarkHasAnchor(children[i], Has);
        }
        if (!HasSiblingCombinator && !HasStructuralPseudo) return;
        if (_unconstrainedStructureDeep)
        {
            var pb = RenderBox.Get(parent);
            pb.RestyleChildren = true;
            pb.RestyleChildSubtrees = true;
            parent.MarkDirty(ElementDirtyFlags.Style);
            return;
        }
        bool allChildren = _unconstrainedStructureShallow;
        bool allDeep = false;
        var matched = _matchedStructureScratch;
        matched.Clear();
        bool anyMatchedDeep = false;
        for (int i = 0; i < _structureRules.Count; i++)
        {
            var r = _structureRules[i];
            if (!r.Parent.Matches(parent)) continue;
            if (r.Child.Kind == CompoundFilter.KindAny)
            {
                allChildren = true;
                if (r.Deep) { allDeep = true; break; }
            }
            else
            {
                matched.Add(r);
                if (r.Deep) anyMatchedDeep = true;
            }
        }
        if (allChildren)
        {
            var pb = RenderBox.Get(parent);
            pb.RestyleChildren = true;
            if (allDeep) pb.RestyleChildSubtrees = true;
            parent.MarkDirty(ElementDirtyFlags.Style);
            if (allDeep || matched.Count == 0) { matched.Clear(); return; }
        }
        int matchedCount = matched.Count;
        if (matchedCount == 0) return;
        var ch = parent.Children;
        for (int ci = 0; ci < ch.Count; ci++)
        {
            var c = ch[ci];
            if (c.IsTextNode) continue;
            bool alreadyStyleDirty = (c.DirtyFlags & ElementDirtyFlags.Style) != 0;
            if (alreadyStyleDirty && (!anyMatchedDeep || (c.Render is { RestyleSubtree: true }))) continue;
            bool hit = false, deep = false;
            for (int ri = 0; ri < matchedCount; ri++)
            {
                var r = matched[ri];
                if (!r.Child.Matches(c)) continue;
                hit = true;
                if (r.Deep) { deep = true; break; }
            }
            if (!hit) continue;
            if (deep) RenderBox.Get(c).RestyleSubtree = true;
            if (!alreadyStyleDirty) c.MarkDirty(ElementDirtyFlags.Style);
        }
        matched.Clear();
    }

    internal static PseudoStates MapState(PseudoClass pc) => pc switch
    {
        PseudoClass.Hover => PseudoStates.Hover,
        PseudoClass.DragOver => PseudoStates.DragOver,
        PseudoClass.Active => PseudoStates.Active,
        PseudoClass.Focus => PseudoStates.Focus,
        PseudoClass.FocusVisible => PseudoStates.FocusVisible,
        PseudoClass.FocusWithin => PseudoStates.FocusWithin,
        PseudoClass.Disabled or PseudoClass.Enabled => PseudoStates.Disabled,
        PseudoClass.Checked => PseudoStates.Checked,
        PseudoClass.PlaceholderShown => PseudoStates.PlaceholderShown,
        _ => PseudoStates.None,
    };
}
