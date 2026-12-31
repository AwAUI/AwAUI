using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Selectors;

/// <summary>组合器。</summary>
public enum Combinator : byte
{
    /// <summary>后代（空白）。</summary>
    Descendant,
    /// <summary>子（<c>&gt;</c>）。</summary>
    Child,
    /// <summary>紧邻兄弟（<c>+</c>）。</summary>
    NextSibling,
    /// <summary>后续兄弟（<c>~</c>）。</summary>
    SubsequentSibling,
}

/// <summary>选择器列表（逗号分隔）。</summary>
public sealed class SelectorList
{
    internal static readonly SelectorList EmptyList = new(Array.Empty<ComplexSelector>());

    internal SelectorList(IReadOnlyList<ComplexSelector> selectors)
    {
        Selectors = selectors;
        var max = Specificity.Zero;
        int depth = 0;
        bool memo = false;
        for (int i = 0; i < selectors.Count; i++)
        {
            var s = selectors[i];
            max = Specificity.Max(max, s.Specificity);
            depth = Math.Max(depth, s.MatchDepth);
            if (s.Compounds.Count > 1) memo = true;
        }
        MaxSpecificity = max;
        MatchDepth = depth;
        NeedsMemo = memo;
    }

    /// <summary>
    /// 匹配该列表时递归深度的上界（复合选择器个数与嵌套的 <c>:is()</c>/<c>:not()</c>/<c>of S</c>/<c>&amp;</c> 层数之和）。
    /// 解析器据此拒绝过深的选择器，保证匹配不会栈溢出。
    /// </summary>
    internal int MatchDepth { get; }

    /// <summary>
    /// 列表中有带组合器的选择器：作为 <c>:is()</c>/<c>&amp;</c> 等的参数时，一次匹配内按 (列表, 元素) 记忆结果，
    /// 避免嵌套组合器在祖先链上重复求值导致指数级耗时。
    /// </summary>
    internal bool NeedsMemo { get; }

    public IReadOnlyList<ComplexSelector> Selectors { get; }

    public int Count => Selectors.Count;

    public ComplexSelector this[int index] => Selectors[index];

    /// <summary>列表中最大的特异性（<c>:is()</c>、<c>:not()</c> 与 <c>&amp;</c> 的特异性）。</summary>
    public Specificity MaxSpecificity { get; }

    /// <summary>
    /// <c>@scope</c> 规则体的隐式父选择器（<c>:where(:scope)</c>）：其中的嵌套选择器不含 <c>:scope</c> / <c>&amp;</c> 时前补
    /// 零特异性的作用域根，显式的 <c>&amp;</c> 匹配作用域根、特异性取 <see cref="ScopeNestingSpecificity"/>（scope-start 的特异性）。
    /// </summary>
    internal bool IsScopeRoot { get; private set; }

    /// <summary>作用域规则中显式 <c>&amp;</c> 的特异性（CSS Cascade 6：等同 <c>:is(&lt;scope-start&gt;)</c>）。</summary>
    internal Specificity ScopeNestingSpecificity { get; private set; }

    /// <summary>创建 <c>@scope</c> 规则体的隐式父选择器列表（单个 <c>:where(:scope)</c>）。</summary>
    internal static SelectorList CreateScopeRoot(Specificity nestingSpecificity)
    {
        var compound = new CompoundSelector(new SimpleSelector[] { ScopeRootSelector.Explicit }, null, CompoundSelector.NoSelectors, isImplicit: false);
        var complex = new ComplexSelector(new[] { compound }, Array.Empty<Combinator>(), implicitNesting: false, explicitLeadingCombinator: false, default);
        return new SelectorList(new[] { complex }) { IsScopeRoot = true, ScopeNestingSpecificity = nestingSpecificity };
    }

    public void WriteCss(StringBuilder sb)
    {
        for (int i = 0; i < Selectors.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            Selectors[i].WriteCss(sb);
        }
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        WriteCss(sb);
        return sb.ToString();
    }
}

/// <summary>
/// 复杂选择器：若干复合选择器由组合器连接。<see cref="Compounds"/> 按书写顺序（从左到右），
/// <c>Combinators[i]</c> 连接 <c>Compounds[i]</c> 与 <c>Compounds[i + 1]</c>。匹配从最右侧（主体）开始。
/// </summary>
public sealed class ComplexSelector
{
    internal ComplexSelector(CompoundSelector[] compounds, Combinator[] combinators, bool implicitNesting,
        bool explicitLeadingCombinator, SourceRange range)
    {
        Compounds = compounds;
        Combinators = combinators;
        HasImplicitNesting = implicitNesting;
        HasExplicitLeadingCombinator = explicitLeadingCombinator;
        Range = range;
        var spec = Specificity.Zero;
        int inner = 0;
        for (int i = 0; i < compounds.Length; i++)
        {
            var c = compounds[i];
            spec += c.Specificity;
            for (int j = 0; j < c.SimpleItems.Length; j++)
                inner = Math.Max(inner, c.SimpleItems[j].InnerMatchDepth);
            for (int j = 0; j < c.StateItems.Length; j++)
                inner = Math.Max(inner, c.StateItems[j].InnerMatchDepth);
        }
        // :has() 和所有能包含它的子选择器都会增加嵌套深度。平坦选择器无需在建索引时再扫描。
        _containsHas = inner == 0 ? 0 : -1;
        Specificity = spec;
        MatchDepth = compounds.Length + inner;
        HasLocalFollowingTest = implicitNesting && combinators.Length == 1
            && combinators[0] == Combinator.SubsequentSibling && SiblingWalk.IsBatchLocal(Subject);
    }

    internal bool HasLocalFollowingTest { get; }

    /// <summary>匹配递归深度的上界，见 <see cref="SelectorList.MatchDepth"/>。</summary>
    internal int MatchDepth { get; }

    int _containsHas;
    AncestorFilterHashes _ancestorHashes;
    bool _ancestorHashesComputed;

    /// <summary>选择器中（任意嵌套深度，含 <c>&amp;</c> 引用的父选择器）是否含 <c>:has()</c>。</summary>
    public bool ContainsHas
    {
        get
        {
            if (_containsHas < 0) _containsHas = SelectorFeatures.ContainsHas(this, 0) ? 1 : 0;
            return _containsHas == 1;
        }
    }

    /// <summary>预计算的无条件祖先哈希（供 <see cref="AncestorBloomFilter"/> O(1) 快速拒绝）。</summary>
    internal AncestorFilterHashes AncestorHashes
    {
        get
        {
            if (!_ancestorHashesComputed)
            {
                _ancestorHashes = AncestorFilterHashes.Extract(this);
                _ancestorHashesComputed = true;
            }
            return _ancestorHashes;
        }
    }

    public IReadOnlyList<CompoundSelector> Compounds { get; }

    public IReadOnlyList<Combinator> Combinators { get; }

    /// <summary>主体复合选择器（最右侧）。</summary>
    public CompoundSelector Subject => Compounds[Compounds.Count - 1];

    /// <summary>主体上的伪元素；没有则为 null。</summary>
    public PseudoElementSelector? PseudoElement => Subject.PseudoElement;

    public Specificity Specificity { get; }

    /// <summary>嵌套规则中补上了隐式的 <c>&amp;</c>（第一个复合选择器是隐式的）。</summary>
    public bool HasImplicitNesting { get; }

    /// <summary>嵌套规则中以组合器开头的相对选择器（如 <c>&gt; .child</c>）。</summary>
    public bool HasExplicitLeadingCombinator { get; }

    public SourceRange Range { get; }

    /// <summary>按书写形式序列化（不输出隐式的 <c>&amp;</c>）。</summary>
    public void WriteCss(StringBuilder sb) => Write(sb, resolved: false);

    /// <summary>按解析后的形式序列化（隐式 <c>&amp;</c> 也输出）。</summary>
    public string ToResolvedString()
    {
        var sb = new StringBuilder();
        Write(sb, resolved: true);
        return sb.ToString();
    }

    void Write(StringBuilder sb, bool resolved)
    {
        int start = 0;
        if (HasImplicitNesting && !resolved)
        {
            start = 1;
            if (HasExplicitLeadingCombinator)
            {
                sb.Append(CombinatorText(Combinators[0]).Trim());
                sb.Append(' ');
            }
        }
        for (int i = start; i < Compounds.Count; i++)
        {
            if (i > start) sb.Append(CombinatorText(Combinators[i - 1]));
            Compounds[i].WriteCss(sb);
        }
    }

    internal static string CombinatorText(Combinator c) => c switch
    {
        Combinator.Child => " > ",
        Combinator.NextSibling => " + ",
        Combinator.SubsequentSibling => " ~ ",
        _ => " ",
    };

    public override string ToString()
    {
        var sb = new StringBuilder();
        WriteCss(sb);
        return sb.ToString();
    }
}

/// <summary>
/// 复合选择器：无组合器分隔的一串简单选择器。伪元素及其后的伪类单独存放：
/// <see cref="Selectors"/> 作用于原始元素（<c>::part()</c> 时为部件的宿主），<see cref="PseudoElementStates"/> 作用于伪元素本身。
/// </summary>
public sealed class CompoundSelector
{
    internal static readonly SimpleSelector[] NoSelectors = Array.Empty<SimpleSelector>();

    internal CompoundSelector(SimpleSelector[] selectors, PseudoElementSelector? pseudoElement,
        SimpleSelector[] pseudoElementStates, bool isImplicit)
    {
        SimpleItems = selectors;
        PseudoElement = pseudoElement;
        StateItems = pseudoElementStates;
        IsImplicit = isImplicit;
        var spec = Specificity.Zero;
        for (int i = 0; i < selectors.Length; i++) spec += selectors[i].Specificity;
        if (pseudoElement is not null) spec += pseudoElement.Specificity;
        for (int i = 0; i < pseudoElementStates.Length; i++) spec += pseudoElementStates[i].Specificity;
        Specificity = spec;
    }

    internal SimpleSelector[] SimpleItems { get; }
    internal SimpleSelector[] StateItems { get; }

    public IReadOnlyList<SimpleSelector> Selectors => SimpleItems;

    public PseudoElementSelector? PseudoElement { get; }

    /// <summary>伪元素之后的伪类（如 <c>::part(label):hover</c> 中的 <c>:hover</c>）。</summary>
    public IReadOnlyList<SimpleSelector> PseudoElementStates => StateItems;

    /// <summary>是否为嵌套规则补上的隐式 <c>&amp;</c>。</summary>
    public bool IsImplicit { get; }

    public Specificity Specificity { get; }

    public void WriteCss(StringBuilder sb)
    {
        foreach (var s in Selectors) s.WriteCss(sb);
        PseudoElement?.WriteCss(sb);
        foreach (var s in PseudoElementStates) s.WriteCss(sb);
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        WriteCss(sb);
        return sb.ToString();
    }
}

/// <summary>简单选择器封闭基类（C# 15）：匹配逻辑由引擎实现。</summary>
public closed class SimpleSelector
{
    protected SimpleSelector()
    {
    }

    public abstract Specificity Specificity { get; }

    public abstract void WriteCss(StringBuilder sb);

    internal abstract bool Matches(StyleElement element, ref MatchContext context);

    /// <summary>该简单选择器内部嵌套的选择器列表带来的额外匹配递归深度（见 <see cref="SelectorList.MatchDepth"/>）。</summary>
    internal virtual int InnerMatchDepth => 0;

    public override string ToString()
    {
        var sb = new StringBuilder();
        WriteCss(sb);
        return sb.ToString();
    }
}

/// <summary>类型选择器，如 <c>Div</c>。与元素 Tag 按 ASCII 大小写不敏感匹配（<c>input</c> 匹配 <c>Input</c>）。</summary>
public sealed class TypeSelector : SimpleSelector
{
    internal TypeSelector(string name) => Name = name;

    public string Name { get; }

    public override Specificity Specificity => new(0, 0, 1);

    public override void WriteCss(StringBuilder sb) => CssSerializer.WriteIdent(sb, Name);

    internal override bool Matches(StyleElement element, ref MatchContext context) => AsciiCase.EqualsIgnoreCase(element.Tag, Name);
}

/// <summary>通配选择器 <c>*</c>。</summary>
public sealed class UniversalSelector : SimpleSelector
{
    internal static readonly UniversalSelector Instance = new();

    UniversalSelector()
    {
    }

    public override Specificity Specificity => Specificity.Zero;

    public override void WriteCss(StringBuilder sb) => sb.Append('*');

    internal override bool Matches(StyleElement element, ref MatchContext context) => true;
}

/// <summary>ID 选择器 <c>#id</c>（大小写敏感）。</summary>
public sealed class IdSelector : SimpleSelector
{
    internal IdSelector(string id) => Id = id;

    public string Id { get; }

    public override Specificity Specificity => new(1, 0, 0);

    public override void WriteCss(StringBuilder sb)
    {
        sb.Append('#');
        CssSerializer.WriteIdent(sb, Id);
    }

    internal override bool Matches(StyleElement element, ref MatchContext context) => string.Equals(element.Id, Id, StringComparison.Ordinal);
}

/// <summary>类选择器 <c>.name</c>（大小写敏感）。</summary>
public sealed class ClassSelector : SimpleSelector
{
    internal ClassSelector(string name) => Name = name;

    public string Name { get; }

    public override Specificity Specificity => new(0, 1, 0);

    public override void WriteCss(StringBuilder sb)
    {
        sb.Append('.');
        CssSerializer.WriteIdent(sb, Name);
    }

    internal override bool Matches(StyleElement element, ref MatchContext context) => element.HasClass(Name);
}

/// <summary>属性选择器的运算符。</summary>
public enum AttributeOperator : byte
{
    /// <summary><c>[attr]</c></summary>
    Exists,
    /// <summary><c>[attr=v]</c></summary>
    Equals,
    /// <summary><c>[attr~=v]</c>：空白分隔的列表包含 v。</summary>
    Includes,
    /// <summary><c>[attr|=v]</c>：等于 v 或以 <c>v-</c> 开头。</summary>
    DashMatch,
    /// <summary><c>[attr^=v]</c></summary>
    Prefix,
    /// <summary><c>[attr$=v]</c></summary>
    Suffix,
    /// <summary><c>[attr*=v]</c></summary>
    Substring,
}

/// <summary>属性值的大小写敏感性标志。</summary>
public enum AttributeCaseSensitivity : byte
{
    /// <summary>未指定：大小写敏感。</summary>
    Default,
    /// <summary><c>i</c>：ASCII 大小写不敏感。</summary>
    Insensitive,
    /// <summary><c>s</c>：大小写敏感。</summary>
    Sensitive,
}

/// <summary>属性选择器。属性名按书写原样交给 <see cref="StyleElement.GetAttribute"/>。</summary>
public sealed class AttributeSelector : SimpleSelector
{
    readonly ulong _nameBit;

    internal AttributeSelector(string name, AttributeOperator op, string value, AttributeCaseSensitivity caseSensitivity)
    {
        Name = name;
        Operator = op;
        Value = value;
        CaseSensitivity = caseSensitivity;
        _nameBit = StyleElement.AttributeNameBit(name);
    }

    public string Name { get; }

    public AttributeOperator Operator { get; }

    public string Value { get; }

    public AttributeCaseSensitivity CaseSensitivity { get; }

    public override Specificity Specificity => new(0, 1, 0);

    public override void WriteCss(StringBuilder sb)
    {
        sb.Append('[');
        CssSerializer.WriteIdent(sb, Name);
        if (Operator != AttributeOperator.Exists)
        {
            sb.Append(Operator switch
            {
                AttributeOperator.Equals => "=",
                AttributeOperator.Includes => "~=",
                AttributeOperator.DashMatch => "|=",
                AttributeOperator.Prefix => "^=",
                AttributeOperator.Suffix => "$=",
                _ => "*=",
            });
            CssSerializer.WriteString(sb, Value);
            if (CaseSensitivity == AttributeCaseSensitivity.Insensitive) sb.Append(" i");
            else if (CaseSensitivity == AttributeCaseSensitivity.Sensitive) sb.Append(" s");
        }
        sb.Append(']');
    }

    internal override bool Matches(StyleElement element, ref MatchContext context)
    {
        if ((element.AttributeNameFilter & _nameBit) == 0) return false;
        var actual = element.GetAttribute(Name);
        if (actual is null) return false;
        bool ic = CaseSensitivity == AttributeCaseSensitivity.Insensitive;
        switch (Operator)
        {
            case AttributeOperator.Exists:
                return true;
            case AttributeOperator.Equals:
                return ic
                    ? actual.Length == Value.Length && AsciiCase.RegionEquals(actual, 0, Value, 0, Value.Length, ignoreCase: true)
                    : string.Equals(actual, Value, StringComparison.Ordinal);
            case AttributeOperator.Includes:
            {
                if (Value.Length == 0 || ContainsWhitespace(Value)) return false;
                int i = 0;
                while (i < actual.Length)
                {
                    while (i < actual.Length && IsWhitespace(actual[i])) i++;
                    int start = i;
                    while (i < actual.Length && !IsWhitespace(actual[i])) i++;
                    if (i - start == Value.Length && AsciiCase.RegionEquals(actual, start, Value, 0, Value.Length, ic)) return true;
                }
                return false;
            }
            case AttributeOperator.DashMatch:
                return AsciiCase.StartsWith(actual, Value, ic) && (actual.Length == Value.Length || actual[Value.Length] == '-');
            case AttributeOperator.Prefix:
                return Value.Length > 0 && AsciiCase.StartsWith(actual, Value, ic);
            case AttributeOperator.Suffix:
                return Value.Length > 0 && AsciiCase.EndsWith(actual, Value, ic);
            default:
                return Value.Length > 0 && AsciiCase.Contains(actual, Value, ic);
        }
    }

    static bool IsWhitespace(char c) => c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\f';

    static bool ContainsWhitespace(string s)
    {
        foreach (char c in s)
            if (IsWhitespace(c)) return true;
        return false;
    }
}

/// <summary>受支持的关键字伪类（design/08 的支持范围）。</summary>
public enum PseudoClass : byte
{
    Hover,
    Active,
    Focus,
    FocusVisible,
    FocusWithin,
    Disabled,
    Enabled,
    Checked,
    PlaceholderShown,
    FirstChild,
    LastChild,
    OnlyChild,
    FirstOfType,
    LastOfType,
    OnlyOfType,
    Empty,
    Root,
    Scope,
    /// <summary><c>:host</c>：AwAUI 没有 Shadow DOM，永不匹配（但不使所在的选择器列表无效）。</summary>
    Host,
    // ---- 表单与文档状态：由 StyleElement.MatchesStatePseudoClass 提供 ----
    Required,
    Optional,
    Valid,
    Invalid,
    UserValid,
    UserInvalid,
    ReadOnly,
    ReadWrite,
    Indeterminate,
    Default,
    InRange,
    OutOfRange,
    Autofill,
    Open,
    Closed,
    PopoverOpen,
    Modal,
    Fullscreen,
    Target,
    TargetWithin,
    Visited,
    Link,
    AnyLink,
    LocalLink,
    Defined,
    Playing,
    Paused,
    DragOver,
}

/// <summary>关键字伪类，如 <c>:hover</c>、<c>:first-child</c>。</summary>
public sealed class PseudoClassSelector : SimpleSelector
{
    internal PseudoClassSelector(PseudoClass pseudoClass) => PseudoClass = pseudoClass;

    public PseudoClass PseudoClass { get; }

    public override Specificity Specificity => new(0, 1, 0);

    /// <summary>
    /// 是否为用户交互/元素状态类伪类：可出现在伪元素之后（<c>::part(x):hover</c>、<c>::file-selector-button:hover</c>）。
    /// </summary>
    public bool IsStatePseudoClass => PseudoClass <= PseudoClass.PlaceholderShown || PseudoClass >= PseudoClass.Required;

    /// <summary>是否由 <see cref="StyleElement.MatchesStatePseudoClass"/> 判定（表单与文档状态）。</summary>
    public bool IsHookedState => PseudoClass is >= PseudoClass.Required and <= PseudoClass.Paused;

    internal static string NameOf(PseudoClass pc) => pc switch
    {
        PseudoClass.Hover => "hover",
        PseudoClass.DragOver => "drag-over",
        PseudoClass.Active => "active",
        PseudoClass.Focus => "focus",
        PseudoClass.FocusVisible => "focus-visible",
        PseudoClass.FocusWithin => "focus-within",
        PseudoClass.Disabled => "disabled",
        PseudoClass.Enabled => "enabled",
        PseudoClass.Checked => "checked",
        PseudoClass.PlaceholderShown => "placeholder-shown",
        PseudoClass.FirstChild => "first-child",
        PseudoClass.LastChild => "last-child",
        PseudoClass.OnlyChild => "only-child",
        PseudoClass.FirstOfType => "first-of-type",
        PseudoClass.LastOfType => "last-of-type",
        PseudoClass.OnlyOfType => "only-of-type",
        PseudoClass.Empty => "empty",
        PseudoClass.Root => "root",
        PseudoClass.Scope => "scope",
        PseudoClass.Host => "host",
        PseudoClass.Required => "required",
        PseudoClass.Optional => "optional",
        PseudoClass.Valid => "valid",
        PseudoClass.Invalid => "invalid",
        PseudoClass.UserValid => "user-valid",
        PseudoClass.UserInvalid => "user-invalid",
        PseudoClass.ReadOnly => "read-only",
        PseudoClass.ReadWrite => "read-write",
        PseudoClass.Indeterminate => "indeterminate",
        PseudoClass.Default => "default",
        PseudoClass.InRange => "in-range",
        PseudoClass.OutOfRange => "out-of-range",
        PseudoClass.Autofill => "autofill",
        PseudoClass.Open => "open",
        PseudoClass.Closed => "closed",
        PseudoClass.PopoverOpen => "popover-open",
        PseudoClass.Modal => "modal",
        PseudoClass.Fullscreen => "fullscreen",
        PseudoClass.Target => "target",
        PseudoClass.TargetWithin => "target-within",
        PseudoClass.Visited => "visited",
        PseudoClass.Link => "link",
        PseudoClass.AnyLink => "any-link",
        PseudoClass.LocalLink => "local-link",
        PseudoClass.Defined => "defined",
        PseudoClass.Playing => "playing",
        _ => "paused",
    };

    public override void WriteCss(StringBuilder sb)
    {
        sb.Append(':');
        sb.Append(NameOf(PseudoClass));
    }

    internal override bool Matches(StyleElement e, ref MatchContext context)
    {
        switch (PseudoClass)
        {
            case PseudoClass.Hover: return (e.States & PseudoStates.Hover) != 0;
            case PseudoClass.DragOver: return (e.States & PseudoStates.DragOver) != 0;
            case PseudoClass.Active: return (e.States & PseudoStates.Active) != 0;
            case PseudoClass.Focus: return (e.States & PseudoStates.Focus) != 0;
            case PseudoClass.FocusVisible: return (e.States & PseudoStates.FocusVisible) != 0;
            case PseudoClass.FocusWithin: return (e.States & PseudoStates.FocusWithin) != 0;
            case PseudoClass.Disabled: return (e.States & PseudoStates.Disabled) != 0;
            case PseudoClass.Enabled: return e.CanBeDisabled && (e.States & PseudoStates.Disabled) == 0;
            case PseudoClass.Checked: return (e.States & PseudoStates.Checked) != 0;
            case PseudoClass.PlaceholderShown: return (e.States & PseudoStates.PlaceholderShown) != 0;
            case PseudoClass.FirstChild: return e.PreviousSibling is null;
            case PseudoClass.LastChild: return e.NextSibling is null;
            case PseudoClass.OnlyChild: return e.PreviousSibling is null && e.NextSibling is null;
            case PseudoClass.FirstOfType: return NthSelector.HasNoSameTypeSibling(e, false, ref context);
            case PseudoClass.LastOfType: return NthSelector.HasNoSameTypeSibling(e, true, ref context);
            case PseudoClass.OnlyOfType:
                return NthSelector.HasNoSameTypeSibling(e, false, ref context) && NthSelector.HasNoSameTypeSibling(e, true, ref context);
            case PseudoClass.Empty: return e.IsEmpty;
            case PseudoClass.Root: return e.IsRoot;
            // @scope 中 :scope 是作用域根；其余样式表上下文中即根元素
            case PseudoClass.Scope: return context.MatchesScope(e);
            case PseudoClass.Host: return false;
            default: return e.MatchesStatePseudoClass(PseudoClass);
        }
    }
}

/// <summary><c>:nth-*()</c> 伪类的种类。</summary>
public enum NthKind : byte
{
    Child,
    LastChild,
    OfType,
    LastOfType,
}

/// <summary><c>:nth-child(An+B [of S])</c>、<c>:nth-last-child()</c>、<c>:nth-of-type()</c>、<c>:nth-last-of-type()</c>。</summary>
public sealed class NthSelector : SimpleSelector
{
    internal NthSelector(NthKind nthKind, int a, int b, SelectorList? of)
    {
        NthKind = nthKind;
        A = a;
        B = b;
        Of = of;
        if (of is null) return;
        // 单个局部测试（如 of .eligible）不需要遍历列表或回溯组合器。
        _singleLocalFilter = of is [{ Compounds: [{ Selectors.Count: 1 } compound] }]
            && SiblingWalk.IsBatchLocal(compound);
        for (int i = 0; i < of.Count; i++)
            if (of[i].ContainsHas) { _filterHas = true; break; }
    }

    readonly bool _filterHas;
    readonly bool _singleLocalFilter;

    internal bool MatchesFilter(StyleElement element, ref MatchContext context)
        => _singleLocalFilter ? Of![0].Subject.Selectors[0].Matches(element, ref context)
            : SelectorMatcher.MatchesAny(Of!, element, ref context);

    public NthKind NthKind { get; }

    public int A { get; }

    public int B { get; }

    /// <summary><c>of S</c> 子句；没有则为 null。</summary>
    public SelectorList? Of { get; }

    public override Specificity Specificity => new Specificity(0, 1, 0) + (Of?.MaxSpecificity ?? Specificity.Zero);

    internal override int InnerMatchDepth => Of is null ? 0 : Of.MatchDepth + 1;

    public override void WriteCss(StringBuilder sb)
    {
        sb.Append(NthKind switch
        {
            NthKind.Child => ":nth-child(",
            NthKind.LastChild => ":nth-last-child(",
            NthKind.OfType => ":nth-of-type(",
            _ => ":nth-last-of-type(",
        });
        sb.Append(FormatAnB(A, B));
        if (Of is not null)
        {
            sb.Append(" of ");
            Of.WriteCss(sb);
        }
        sb.Append(')');
    }

    /// <summary>按 CSSOM 规则序列化 An+B。</summary>
    public static string FormatAnB(int a, int b)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (a == 0) return b.ToString(inv);
        string s = a == 1 ? "n" : a == -1 ? "-n" : a.ToString(inv) + "n";
        if (b > 0) s += "+" + b.ToString(inv);
        else if (b < 0) s += b.ToString(inv);
        return s;
    }

    /// <summary>1 基位置 <paramref name="index"/> 是否满足 An+B（存在 n ≥ 0）。</summary>
    public static bool MatchesIndex(int a, int b, int index)
    {
        long diff = (long)index - b;
        if (a == 0) return diff == 0;
        return diff % a == 0 && diff / a >= 0;
    }

    internal override bool Matches(StyleElement e, ref MatchContext context)
    {
        bool forward = NthKind is NthKind.LastChild or NthKind.LastOfType;
        bool ofType = NthKind is NthKind.OfType or NthKind.LastOfType;
        // 无过滤条件时保留宿主的索引接口（UI 中为 O(1)）；匹配器自身的兄弟遍历纳入 :has() 预算。
        if (!ofType && Of is null)
            return MatchesIndex(A, B, forward ? e.GetChildIndexFromEnd() : e.GetChildIndex());
        var batch = !_filterHas && !context.InsideHas && context.ScopeRoot is null
            && context.HasCache is { BatchActive: true } cache ? cache : null;
        if (Of is not null)
        {
            if (!forward && _singleLocalFilter && batch?.ExistingSiblings is { } walks
                && walks.TryAdvanceReverse(this, e, out int known))
                return MatchesIndex(A, B, known);
            if (!MatchesFilter(e, ref context)) return false;
        }
        if (batch is not null)
            return MatchesIndex(A, B, BatchRank(e, forward, ofType, batch.Siblings, ref context));
        int index = 1;
        for (var s = forward ? e.NextSibling : e.PreviousSibling; s is not null; s = forward ? s.NextSibling : s.PreviousSibling)
        {
            if (!context.VisitSelectorWalkStep()) return false;
            if (ofType ? AsciiCase.EqualsIgnoreCase(s.Tag, e.Tag) : MatchesFilter(s, ref context)) index++;
            if (context.HasBudgetExceeded) return false;
        }
        return MatchesIndex(A, B, index);
    }

    // 只有已经通过过滤的节点才写入。跳过的兄弟也要逐个检查，不能假定按连续顺序解析。
    int BatchRank(StyleElement e, bool fromEnd, bool ofType, SiblingWalk walks, ref MatchContext context)
    {
        string? tag = ofType ? e.Tag : null;
        var ranks = walks.RanksFor(this, e, tag);
        if (ranks is not null && ranks.TryGetValue(e, out int indexed)) return indexed;
        var prior = walks.Resume(this, e, tag);
        if (ReferenceEquals(prior.Anchor, e)) return prior.Rank;
        int rank = 1;
        StyleElement? previous = null;
        if (ranks is null && prior.Anchor is not null)
        {
            previous = e.PreviousSibling;
            // 正序访问时，直接前驱已经通过同一个过滤条件，两个计数方向都能直接换算。
            if (ReferenceEquals(previous, prior.Anchor))
            {
                rank = prior.Rank + (fromEnd ? -1 : 1);
                walks.Store(new(this, tag, e, rank, null));
                return rank;
            }
            // 对序号查询，Witness 记录上一次读取的直接前驱。逆序连续访问时不必反向试探。
            if (ReferenceEquals(e, prior.Witness))
            {
                rank = prior.Rank + (fromEnd ? 1 : -1);
                walks.Store(new(this, tag, e, rank, previous));
                return rank;
            }
            // 跳过兄弟时仍然限距查找，并逐个判断过滤条件。
            int distance = 1;
            var near = fromEnd ? previous : e.NextSibling;
            for (int i = 0; i < 16 && near is not null; i++, near = fromEnd ? near.PreviousSibling : near.NextSibling)
            {
                if (ReferenceEquals(near, prior.Anchor))
                {
                    rank = prior.Rank - distance;
                    walks.Store(new(this, tag, e, rank, previous));
                    return rank;
                }
                if (ofType ? AsciiCase.EqualsIgnoreCase(near.Tag, tag) : MatchesFilter(near, ref context)) distance++;
            }
        }
        else if (!fromEnd) previous = e.PreviousSibling;
        var start = fromEnd ? e.NextSibling : previous;
        int visited = 0;
        for (var x = start; x is not null; x = fromEnd ? x.NextSibling : x.PreviousSibling)
        {
            if (ReferenceEquals(x, prior.Anchor)) { rank += prior.Rank; visited = 0; break; }
            if (ranks is not null && ranks.TryGetValue(x, out int known)) { rank += known; break; }
            visited++;
            if (ofType ? AsciiCase.EqualsIgnoreCase(x.Tag, tag) : MatchesFilter(x, ref context)) rank++;
        }
        // 首次从头计数，且每个前驱都通过了过滤。逆序逐个取回时无需再次求值。
        if (!fromEnd && _singleLocalFilter && prior.Anchor is null && ranks is null && visited > 0 && rank == visited + 1)
        {
            walks.StoreVerifiedPrefix(this, e, rank, previous!);
            return rank;
        }
        // 顺序访问即使跳过很远，只要碰到上次锚点，仍然无需为整组建表。
        if (ranks is null && visited > 32 && prior.Anchor is not null && ReferenceEquals(e.Parent, prior.Anchor.Parent))
            walks.TryIndex(this, e, tag, rank, fromEnd, ref context);
        walks.Store(new(this, tag, e, rank, previous));
        return rank;
    }

    internal static bool HasNoSameTypeSibling(StyleElement e, bool forward, ref MatchContext context)
    {
        for (var s = forward ? e.NextSibling : e.PreviousSibling; s is not null; s = forward ? s.NextSibling : s.PreviousSibling)
            if (!context.VisitSelectorWalkStep() || AsciiCase.EqualsIgnoreCase(s.Tag, e.Tag)) return false;
        return true;
    }
}

/// <summary>逻辑伪类的种类。</summary>
public enum LogicalKind : byte
{
    Not,
    Is,
    Where,
}

/// <summary><c>:not()</c>、<c>:is()</c>、<c>:where()</c>。</summary>
public sealed class LogicalSelector : SimpleSelector
{
    internal LogicalSelector(LogicalKind logicalKind, SelectorList arguments)
    {
        LogicalKind = logicalKind;
        Arguments = arguments;
    }

    public LogicalKind LogicalKind { get; }

    /// <summary>参数列表。<c>:is()</c> 与 <c>:where()</c> 是宽容列表，无效项已被丢弃（可能为空，此时不匹配任何元素）。</summary>
    public SelectorList Arguments { get; }

    public override Specificity Specificity => LogicalKind == LogicalKind.Where ? Specificity.Zero : Arguments.MaxSpecificity;

    internal override int InnerMatchDepth => Arguments.MatchDepth + 1;

    public override void WriteCss(StringBuilder sb)
    {
        sb.Append(LogicalKind switch { LogicalKind.Not => ":not(", LogicalKind.Is => ":is(", _ => ":where(" });
        Arguments.WriteCss(sb);
        sb.Append(')');
    }

    internal override bool Matches(StyleElement element, ref MatchContext context)
    {
        bool any = SelectorMatcher.MatchesAny(Arguments, element, ref context);
        return !context.HasBudgetExceeded && (LogicalKind == LogicalKind.Not ? !any : any);
    }
}

/// <summary>
/// 嵌套选择器 <c>&amp;</c>。嵌套规则中绑定到父规则的选择器列表，行为与特异性同 <c>:is(父选择器)</c>；
/// 不在嵌套规则中时等同 <c>:scope</c>（根元素），特异性为 0。
/// </summary>
public sealed class NestingSelector : SimpleSelector
{
    internal NestingSelector(SelectorList? parent) => Parent = parent;

    /// <summary>绑定的父选择器列表；顶层为 null。</summary>
    public SelectorList? Parent { get; }

    public override Specificity Specificity => Parent is null ? Specificity.Zero
        : Parent.IsScopeRoot ? Parent.ScopeNestingSpecificity : Parent.MaxSpecificity;

    internal override int InnerMatchDepth => Parent is null ? 0 : Parent.MatchDepth + 1;

    public override void WriteCss(StringBuilder sb) => sb.Append('&');

    internal override bool Matches(StyleElement element, ref MatchContext context)
        => Parent is null ? element.IsRoot : SelectorMatcher.MatchesAny(Parent, element, ref context);
}

/// <summary>受支持的伪元素。</summary>
public enum PseudoElementKind : byte
{
    /// <summary>不针对伪元素（普通元素）。</summary>
    None,
    Before,
    After,
    Placeholder,
    Selection,
    /// <summary><c>::part(name …)</c>：匹配组件内部暴露为 part 的元素本身。</summary>
    Part,
    /// <summary><c>::marker</c>（列表项标记）。</summary>
    Marker,
    /// <summary><c>::backdrop</c>（模态与全屏元素下的背景层）。</summary>
    Backdrop,
    /// <summary><c>::file-selector-button</c>：只有请求该伪元素的元素（如文件输入）才会用到。</summary>
    FileSelectorButton,
    /// <summary><c>::first-letter</c>。</summary>
    FirstLetter,
    /// <summary><c>::first-line</c>。</summary>
    FirstLine,
    /// <summary><c>::details-content</c>。</summary>
    DetailsContent,
    /// <summary>
    /// 浏览器私有的 <c>::-webkit-*</c> 伪元素（Chromium 把未知的 <c>-webkit-</c> 伪元素视为有效）：解析通过、永不匹配。
    /// </summary>
    Vendor,
}

/// <summary>伪元素选择器。</summary>
public sealed class PseudoElementSelector : SimpleSelector
{
    internal static readonly IReadOnlyList<string> NoParts = Array.Empty<string>();

    internal PseudoElementSelector(PseudoElementKind pseudoElement, IReadOnlyList<string> partNames, bool legacySyntax, string? vendorName = null)
    {
        PseudoElement = pseudoElement;
        PartNames = partNames;
        IsLegacySyntax = legacySyntax;
        VendorName = vendorName;
    }

    public PseudoElementKind PseudoElement { get; }

    /// <summary><c>::part()</c> 的名称列表。</summary>
    public IReadOnlyList<string> PartNames { get; }

    /// <summary>是否以 CSS2 的单冒号形式书写（<c>:before</c>）。</summary>
    public bool IsLegacySyntax { get; }

    /// <summary><see cref="PseudoElementKind.Vendor"/> 的原名（如 <c>-webkit-scrollbar</c>）。</summary>
    public string? VendorName { get; }

    public override Specificity Specificity => new(0, 0, 1);

    public override void WriteCss(StringBuilder sb)
    {
        switch (PseudoElement)
        {
            case PseudoElementKind.Before: sb.Append("::before"); break;
            case PseudoElementKind.After: sb.Append("::after"); break;
            case PseudoElementKind.Placeholder: sb.Append("::placeholder"); break;
            case PseudoElementKind.Selection: sb.Append("::selection"); break;
            case PseudoElementKind.Marker: sb.Append("::marker"); break;
            case PseudoElementKind.Backdrop: sb.Append("::backdrop"); break;
            case PseudoElementKind.FileSelectorButton: sb.Append("::file-selector-button"); break;
            case PseudoElementKind.FirstLetter: sb.Append("::first-letter"); break;
            case PseudoElementKind.FirstLine: sb.Append("::first-line"); break;
            case PseudoElementKind.DetailsContent: sb.Append("::details-content"); break;
            case PseudoElementKind.Vendor: sb.Append("::"); CssSerializer.WriteIdent(sb, VendorName ?? string.Empty); break;
            default:
                sb.Append("::part(");
                for (int i = 0; i < PartNames.Count; i++)
                {
                    if (i > 0) sb.Append(' ');
                    CssSerializer.WriteIdent(sb, PartNames[i]);
                }
                sb.Append(')');
                break;
        }
    }

    /// <summary>对 <c>::part()</c>：元素是否暴露了全部名称。其他伪元素由匹配器按目标种类判定。</summary>
    internal override bool Matches(StyleElement element, ref MatchContext context)
    {
        if (PseudoElement != PseudoElementKind.Part) return true;
        var parts = element.Parts;
        nextPart:
        foreach (var name in PartNames)
        {
            for (int i = 0; i < parts.Count; i++)
                if (string.Equals(parts[i], name, StringComparison.Ordinal))
                    continue nextPart;
            return false;
        }
        return true;
    }
}

/// <summary>
/// <c>:has(&lt;relative-selector-list&gt;)</c>（Selectors 4 §14.2）：锚点元素的后代（<c>&gt;</c> / 后代组合器）或后续兄弟
/// （<c>+</c> / <c>~</c>）中存在匹配相对选择器的元素。
/// <para>
/// 实现：每个相对选择器的第一个复合选择器是隐式的锚点（只匹配当前锚点元素），按组合器决定候选范围（子树、受深度限制的子树、
/// 后续兄弟或兄弟的子树），对每个候选自右向左匹配。结果在一次样式重算批次内按 (选择器, 锚点) 缓存
/// （<see cref="Cascade.StyleEngine.BeginRecalcBatch"/>），批次外只在一次元素解析内缓存。
/// 复杂度：一次求值 O(候选数 × 选择器匹配开销)。嵌套的 <c>:has()</c> 与 <c>:has()</c> 中的伪元素按规范无效；
/// 每次元素解析与每个重算批次都有遍历上限（<see cref="HasMatchCache"/>）。预算耗尽时，当前顶层选择器不匹配。
/// </para>
/// </summary>
public sealed class HasSelector : SimpleSelector
{
    internal HasSelector(SelectorList arguments)
    {
        Arguments = arguments;
        _allLocalFollowing = arguments.Count != 0;
        for (int i = 0; i < arguments.Count && _allLocalFollowing; i++)
            _allLocalFollowing = arguments[i].HasLocalFollowingTest;
    }

    readonly bool _allLocalFollowing;

    /// <summary>相对选择器列表；每项的第一个复合选择器是隐式的锚点（<see cref="ComplexSelector.HasImplicitNesting"/> 为真）。</summary>
    public SelectorList Arguments { get; }

    public override Specificity Specificity => Arguments.MaxSpecificity;

    internal override int InnerMatchDepth => Arguments.MatchDepth + 1;

    public override void WriteCss(StringBuilder sb)
    {
        sb.Append(":has(");
        Arguments.WriteCss(sb);
        sb.Append(')');
    }

    internal override bool Matches(StyleElement element, ref MatchContext context)
    {
        context.EvaluatedHas = true;
        // 没有缓存（公共 Matches 等）时为这次顶层匹配创建一个：结果缓存与访问预算同样生效
        var cache = context.HasCache ??= new HasMatchCache();
        if (cache.TryGet(this, element, out bool cached)) return cached;
        bool result = Evaluate(element, ref context);
        if (!context.EvaluatedScope) cache.Set(this, element, result);
        return result;
    }

    bool Evaluate(StyleElement anchor, ref MatchContext context)
    {
        var savedAnchor = context.HasAnchor;
        var savedParent = context.HasAnchorParent;
        var savedRelative = context.HasRelative;
        context.HasAnchor = anchor;
        context.HasAnchorParent = anchor.Parent;
        try
        {
            var sels = Arguments.Selectors;
            for (int i = 0; i < sels.Count; i++)
            {
                var rel = sels[i];
                context.HasRelative = rel;
                if (rel.HasLocalFollowingTest && context.ScopeRoot is null && context.HasCache is { BatchActive: true } batch)
                {
                    bool matched = MatchSimpleFollowing(rel, anchor, batch, ref context);
                    if (matched || _allLocalFollowing) return matched;
                }
                else if (MatchRelative(rel, anchor, ref context)) return true;
                if (context.HasBudgetExceeded) break;
            }
            return false;
        }
        finally
        {
            context.HasAnchor = savedAnchor;
            context.HasAnchorParent = savedParent;
            context.HasRelative = savedRelative;
        }
    }

    // :has(~ .x) 的候选已经是同一父节点下的后续兄弟，无需再沿前序链找回锚点。
    // 只向后搜索，不能用一次未必成功的反向试探挤占候选访问预算。
    bool MatchSimpleFollowing(ComplexSelector rel, StyleElement anchor, HasMatchCache batch, ref MatchContext context)
    {
        if (anchor.NextSibling is not { } first) return false;
        // 全是局部 ~ 时可共用后缀的结果。混有 + 或后代时，整个 :has 的结果不能代表其中的 ~ 分支。
        object key = _allLocalFollowing ? this : rel;
        var walks = batch.Siblings;
        var prior = walks.ResumeFollowing(key, anchor);
        // Anchor 是已经证明可以复用的第一个兄弟，Rank 是连续可复用的位置数。
        if (ReferenceEquals(anchor, prior.Anchor))
        {
            if (prior.Rank > 1)
            {
                if (!Visit(ref context)) return false;
                walks.Store(prior with { Anchor = first, Rank = prior.Rank - 1 });
            }
            return prior.Witness is not null;
        }
        bool canReuseSuffix = _allLocalFollowing && batch.Count != 0;
        int branches = _allLocalFollowing ? Arguments.Count : 1;
        var tests = rel.Subject.Selectors;
        // 按序走到上次命中位置属于正常连续访问，新区间也不需要稀疏取样。
        bool sample = canReuseSuffix && prior.Anchor is not null && !ReferenceEquals(anchor, prior.Witness) && walks.CanSampleSuffix;
        bool sampled = false;
        // 两个局部分支可以共用一次遍历，命中时省去了返回锚点的回溯。
        // 更多分支按顺序查找，避免未命中的备选分支抢先耗尽预算。
        for (int i = 0; ; i++)
        {
            int distance = 0;
            StyleElement? witness = first;
            for (; witness is not null; witness = witness.NextSibling)
            {
                distance++;
                if (!Visit(ref context)) return false;
                if (SelectorMatcher.MatchSimple(tests, witness, ref context)) break;
                if (branches == 2)
                {
                    if (!Visit(ref context)) return false;
                    if (SelectorMatcher.MatchSimple(Arguments[1].Subject.Selectors, witness, ref context)) break;
                }
                if (context.HasBudgetExceeded) return false;
                // 必须先检查节点本身。它作锚点时的结果只覆盖它之后的兄弟。
                if (ReferenceEquals(witness, prior.Anchor))
                {
                    witness = prior.Witness;
                    break;
                }
                if (canReuseSuffix && batch.TryGet(this, witness, out bool cached))
                {
                    if (!cached) witness = null;
                    break;
                }
                if (sample && i == 0) sampled |= walks.SampleSuffix(witness, distance);
            }
            // 否定的缓存不能排除较早的候选命中其他分支。
            if (witness is not null || branches == 2 || i + 1 == branches)
            {
                int reusable = witness is null ? distance : distance - 1;
                if (reusable > 0) walks.Store(new(key, null, first, reusable, witness));
                if (sampled) walks.SaveSuffix(batch, this, reusable, witness is not null);
                return witness is not null;
            }
            tests = Arguments[i + 1].Subject.Selectors;
        }
    }

    static bool MatchRelative(ComplexSelector rel, StyleElement anchor, ref MatchContext context)
    {
        var combinators = rel.Combinators;
        bool leadingSibling = combinators[0] is Combinator.NextSibling or Combinator.SubsequentSibling;
        bool anyDescendant = false, anyChild = false, allNext = true;
        int childDepth = 0;
        for (int i = 0; i < combinators.Count; i++)
        {
            var c = combinators[i];
            if (c == Combinator.Descendant) anyDescendant = true;
            else if (c == Combinator.Child) { anyChild = true; childDepth++; }
            if (c != Combinator.NextSibling) allNext = false;
        }
        int last = rel.Compounds.Count - 1;
        if (!leadingSibling)
        {
            // 子树：只有子组合器时深度不超过子组合器个数
            int maxDepth = anyDescendant ? int.MaxValue : childDepth;
            return ScanSubtree(rel, last, anchor, maxDepth, ref context);
        }
        int siblingLimit = allNext ? combinators.Count : int.MaxValue;
        int n = 0;
        for (var s = anchor.NextSibling; s is not null && n < siblingLimit; s = s.NextSibling, n++)
        {
            if (!Visit(ref context)) return false;
            if (SelectorMatcher.MatchRelativeCandidate(rel, last, s, ref context)) return true;
            if (context.HasBudgetExceeded) return false;
            if ((anyDescendant || anyChild) && ScanSubtree(rel, last, s, anyDescendant ? int.MaxValue : childDepth, ref context)) return true;
            if (context.HasBudgetExceeded) return false;
        }
        return false;
    }

    /// <summary>非递归地遍历 <paramref name="root"/> 的后代（不含自身），深度不超过 <paramref name="maxDepth"/>。</summary>
    static bool ScanSubtree(ComplexSelector rel, int last, StyleElement root, int maxDepth, ref MatchContext context)
    {
        if (maxDepth <= 0) return false;
        var node = root.FirstChild;
        int depth = 1;
        while (node is not null)
        {
            if (!Visit(ref context)) return false;
            if (SelectorMatcher.MatchRelativeCandidate(rel, last, node, ref context)) return true;
            if (context.HasBudgetExceeded) return false;
            var child = depth < maxDepth ? node.FirstChild : null;
            if (child is not null)
            {
                node = child;
                depth++;
                continue;
            }
            while (node is not null && node.NextSibling is null)
            {
                node = node.Parent;
                depth--;
                if (node is null || ReferenceEquals(node, root) || depth <= 0) return false;
            }
            node = node?.NextSibling;
        }
        return false;
    }

    static bool Visit(ref MatchContext context) => context.VisitHasStep();
}

/// <summary>
/// <c>@scope</c> 中的作用域根（<c>:where(:scope)</c>，零特异性）：作用域规则的隐式前缀与规则体的隐式父选择器。
/// 匹配当前作用域根（<see cref="MatchContext.ScopeRoot"/>）；没有作用域时匹配根元素。
/// </summary>
public sealed class ScopeRootSelector : SimpleSelector
{
    /// <summary>补在选择器前的隐式前缀（序列化时不输出）。</summary>
    internal static readonly ScopeRootSelector Implicit = new();

    /// <summary>规则体的隐式父选择器（序列化为 <c>:where(:scope)</c>）。</summary>
    internal static readonly ScopeRootSelector Explicit = new();

    ScopeRootSelector()
    {
    }

    public override Specificity Specificity => Specificity.Zero;

    public override void WriteCss(StringBuilder sb) => sb.Append(":where(:scope)");

    internal override bool Matches(StyleElement element, ref MatchContext context)
        => context.MatchesScope(element);
}

/// <summary><c>:has()</c> 相对选择器中隐式的锚点：只匹配当前正在求值的 <c>:has()</c> 的锚点元素。</summary>
public sealed class HasAnchorSelector : SimpleSelector
{
    internal static readonly HasAnchorSelector Instance = new();

    HasAnchorSelector()
    {
    }

    public override Specificity Specificity => Specificity.Zero;

    public override void WriteCss(StringBuilder sb) => sb.Append(":scope");

    internal override bool Matches(StyleElement element, ref MatchContext context) => ReferenceEquals(element, context.HasAnchor);
}

/// <summary>元素的书写方向性（<c>:dir()</c>）。</summary>
public enum StyleDirection : byte
{
    Ltr,
    Rtl,
}

/// <summary><c>:dir(ltr | rtl)</c>：按 <see cref="StyleElement.Direction"/> 匹配。</summary>
public sealed class DirSelector : SimpleSelector
{
    internal DirSelector(StyleDirection direction) => Direction = direction;

    public StyleDirection Direction { get; }

    public override Specificity Specificity => new(0, 1, 0);

    public override void WriteCss(StringBuilder sb) => sb.Append(Direction == StyleDirection.Rtl ? ":dir(rtl)" : ":dir(ltr)");

    internal override bool Matches(StyleElement element, ref MatchContext context) => element.Direction == Direction;
}

/// <summary><c>:lang(…)</c>：按 <see cref="StyleElement.Language"/> 做语言范围匹配（前缀以 <c>-</c> 分段，<c>*</c> 通配首段）。</summary>
public sealed class LangSelector : SimpleSelector
{
    internal LangSelector(IReadOnlyList<string> ranges) => Ranges = ranges;

    public IReadOnlyList<string> Ranges { get; }

    public override Specificity Specificity => new(0, 1, 0);

    public override void WriteCss(StringBuilder sb)
    {
        sb.Append(":lang(");
        for (int i = 0; i < Ranges.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            CssSerializer.WriteIdent(sb, Ranges[i]);
        }
        sb.Append(')');
    }

    internal override bool Matches(StyleElement element, ref MatchContext context)
    {
        string? lang = null;
        int guard = 0;
        for (var e = element; e is not null && guard++ < 4096; e = e.Parent)
        {
            if (!context.VisitSelectorWalkStep()) return false;
            lang = e.Language;
            if (lang is not null) break;
        }
        if (lang is null) return false;
        foreach (var range in Ranges)
        {
            if (range.Length == 0) continue;
            if (range == "*") return lang.Length > 0;
            if (range.StartsWith("*-", StringComparison.Ordinal))
            {
                int dash = lang.IndexOf('-');
                if (dash >= 0 && AsciiCase.StartsWith(lang.Substring(dash), range.Substring(1), ignoreCase: true)
                    && (lang.Length == dash + range.Length - 1 || lang[dash + range.Length - 1] == '-')) return true;
                continue;
            }
            if (AsciiCase.StartsWith(lang, range, ignoreCase: true) && (lang.Length == range.Length || lang[range.Length] == '-')) return true;
        }
        return false;
    }
}

/// <summary><c>:host(&lt;compound&gt;)</c> 与 <c>:host-context(&lt;compound&gt;)</c>：没有 Shadow DOM，永不匹配。</summary>
public sealed class HostFunctionSelector : SimpleSelector
{
    internal HostFunctionSelector(bool context, SelectorList argument)
    {
        IsContext = context;
        Argument = argument;
    }

    /// <summary>是否为 <c>:host-context()</c>。</summary>
    public bool IsContext { get; }

    public SelectorList Argument { get; }

    public override Specificity Specificity => new Specificity(0, 1, 0) + Argument.MaxSpecificity;

    internal override int InnerMatchDepth => Argument.MatchDepth + 1;

    public override void WriteCss(StringBuilder sb)
    {
        sb.Append(IsContext ? ":host-context(" : ":host(");
        Argument.WriteCss(sb);
        sb.Append(')');
    }

    internal override bool Matches(StyleElement element, ref MatchContext context) => false;
}

/// <summary>选择器结构的查询（深度有界：解析器已把嵌套限制在 <see cref="SelectorParser.MaxMatchDepth"/> 以内）。</summary>
internal static class SelectorFeatures
{
    public static bool ContainsHas(ComplexSelector s, int depth)
    {
        if (depth > 64) return true;
        foreach (var c in s.Compounds)
        {
            foreach (var x in c.Selectors) if (ContainsHas(x, depth)) return true;
            foreach (var x in c.PseudoElementStates) if (ContainsHas(x, depth)) return true;
        }
        return false;
    }

    static bool ContainsHas(SimpleSelector x, int depth) => x switch
    {
        HasSelector => true,
        LogicalSelector l => ContainsHas(l.Arguments, depth + 1),
        NthSelector { Of: { } of } => ContainsHas(of, depth + 1),
        NestingSelector { Parent: { } p } => ContainsHas(p, depth + 1),
        _ => false,
    };

    static bool ContainsHas(SelectorList list, int depth)
    {
        foreach (var s in list.Selectors) if (ContainsHas(s, depth)) return true;
        return false;
    }
}
