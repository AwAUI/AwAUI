using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 由框架维护、供伪类匹配的元素状态。位定义与 <c>AwAUI.Css.Selectors.PseudoStates</c> 保持一致，
/// 样式集成时可直接按位转换。
/// </summary>
[Flags]
public enum PseudoStates
{
    None = 0,
    Hover = 1 << 0,
    Active = 1 << 1,
    Focus = 1 << 2,
    FocusVisible = 1 << 3,
    FocusWithin = 1 << 4,
    Disabled = 1 << 5,
    Checked = 1 << 6,
    PlaceholderShown = 1 << 7,
    DragOver = 1 << 8,
}

/// <summary>元素的脏标记：帧管线的样式、布局、绘制、语义（无障碍）阶段只处理带标记的元素。</summary>
[Flags]
public enum ElementDirtyFlags : byte
{
    None = 0,

    /// <summary>选择器输入变化（id、class、属性、伪状态、内联样式、子元素结构），需要重算样式。</summary>
    Style = 1 << 0,

    /// <summary>需要重新布局（子元素结构、文本、固有尺寸变化）。</summary>
    Layout = 1 << 1,

    /// <summary>需要重录 DisplayList。</summary>
    Paint = 1 << 2,

    /// <summary>无障碍语义（角色、名称、Tab 顺序）变化。</summary>
    Semantics = 1 << 3,

    /// <summary>
    /// 只需要重录绘制的叠加内容（光标、选区、焦点光标），文本与布局的输入都没有变化：与 <see cref="Paint"/> 一样使绘制缓存失效、
    /// 计入受损区域，但不重建段落（不重新整形），也不触发布局遍历。
    /// </summary>
    Overlay = 1 << 4,

    /// <summary>
    /// 子元素的集合或顺序变化（插入、移除、移动）：录制单元要重录（它合成的子列表变了），但元素自身的绘制没有变化——
    /// 受损区域只由被插入 / 移除 / 移动的子元素各自给出，而不是整个元素的墨迹（往长列表末尾追加一行不再整屏重画）。
    /// 段落与替换元素自己绘制子内容，它们的子元素变化仍按自身重绘处理。
    /// </summary>
    Children = 1 << 5,

    /// <summary>
    /// 仅间接合成槽（<see cref="VisualProps"/>）发生变化：无需样式级联、布局或重录 DisplayList，
    /// 只需 O(K) 原地更新 <see cref="Graphics.VisualSlotTable"/> 与 <c>HitSpace</c>（design/39 D83）。
    /// </summary>
    Composite = 1 << 6,

    /// <summary>
    /// 仅动态文本字形槽（<see cref="TextElement"/> 直绑文本）发生变化：尝试与纯合成旁路合并，
    /// O(K) 原地更新 <see cref="Graphics.LiveTextSlotData"/> 而跳过布局与 DisplayList 重录。
    /// </summary>
    LiveText = 1 << 7,

    All = Style | Layout | Paint | Semantics | Overlay | Children | Composite | LiveText,
}

/// <summary>脏标记的组合。</summary>
internal static class DirtyMasks
{
    /// <summary>
    /// 录制结果失效、需要重录：自身绘制（<see cref="ElementDirtyFlags.Paint"/>）、叠加内容（<see cref="ElementDirtyFlags.Overlay"/>）
    /// 或子元素集合（<see cref="ElementDirtyFlags.Children"/>）变化。
    /// </summary>
    public const ElementDirtyFlags Repaint = ElementDirtyFlags.Paint | ElementDirtyFlags.Overlay | ElementDirtyFlags.Children;

    /// <summary>元素自身的像素变化，整个墨迹计入受损区域（不含只改变子元素集合的 <see cref="ElementDirtyFlags.Children"/>）。</summary>
    public const ElementDirtyFlags SelfPaint = ElementDirtyFlags.Paint | ElementDirtyFlags.Overlay;
}

/// <summary>
/// 保留的元素（相当于 DOM 节点）。由协调器创建与修改，应用代码通过 <see cref="Ref{T}"/> 获得它做命令式操作。
/// 只能在所属 <see cref="UIRoot"/> 的 UI 线程上访问。
/// <para>
/// 成员命名刻意与 <c>AwAUI.Css.Selectors.StyleElement</c> 对齐（<see cref="Tag"/>、<see cref="Id"/>、<see cref="Classes"/>、
/// <see cref="HasClass"/>、<see cref="GetAttribute"/>、<see cref="States"/>、<see cref="IsEmpty"/>、<see cref="CanBeDisabled"/>、
/// <see cref="GetChildIndex"/>、<see cref="GetChildIndexFromEnd"/>），样式集成时由一个薄适配器（或改为派生）接入选择器匹配。
/// </para>
/// </summary>
public class Element
{
    static long s_nextId;

    static readonly List<Element> s_noChildren = new(0);
    [ThreadStatic] static Dictionary<string, string[]>? t_classSplitCache;
    [ThreadStatic] static Dictionary<string, string[]>? t_classSplitCachePrev;
    [ThreadStatic] static Stack<Element>? t_rootWalkStack;
    const int MaxClassSplitCacheEntries = 2048;
    const int ClassSplitGenCapacity = MaxClassSplitCacheEntries / 2;

    readonly string _tag;
    string[] _classes = Array.Empty<string>();
    string _classText = "";

    internal Element? _parent;
    internal List<Element> _children = s_noChildren;
    internal int _index;
    internal int _elementIndex;

    PseudoStates _states;
    ElementDirtyFlags _dirty = ElementDirtyFlags.All;
    ElementDirtyFlags _descendantDirty;
    // bit 0: IndicesValid, bit 1: IsTextNode, bit 2: HasTextChildren, bit 3: ShareablePlainType, bit 4: IsButtonType, bit 5: InlineStyle, bit 6: MayHavePresentationalHint
    byte _elemFlags = ElemFlagIndicesValid;
    const byte ElemFlagIndicesValid = 1, ElemFlagIsTextNode = 2, ElemFlagHasTextChildren = 4,
        ElemFlagShareablePlainType = 8, ElemFlagIsButtonType = 16, ElemFlagMayHavePresentationalHint = 64,
        ElemFlagDynamicInlineStyle = 128;

    bool _indicesValid
    {
        get => (_elemFlags & ElemFlagIndicesValid) != 0;
        set => _elemFlags = value ? (byte)(_elemFlags | ElemFlagIndicesValid) : (byte)(_elemFlags & ~ElemFlagIndicesValid);
    }

    bool _hasTextChildren
    {
        get => (_elemFlags & ElemFlagHasTextChildren) != 0;
        set => _elemFlags = value ? (byte)(_elemFlags | ElemFlagHasTextChildren) : (byte)(_elemFlags & ~ElemFlagHasTextChildren);
    }

    internal UIRoot? _root;
    internal Component? _owner;
    internal long _syncStamp;

    /// <summary>帧管线（样式 → 布局 → 绘制）为本元素保存的数据：样式视图、计算样式、布局节点、段落、绘制结果。</summary>
    internal RenderBox? Render;

    // 低频状态按需分配：绝大多数元素（文本、普通容器行）无 id、内联样式、属性、事件处理器、滚动控制器、手势或无障碍覆盖，
    // 移入附加对象后每个 Element 从 272 B 缩减至 ~136 B。
    // 仅有 id、内联样式或响应式直绑时，直接保存字符串或观察者链表。混用时再展开完整状态。
    const byte ElemFlagInlineStyle = 32;
    union ElementData(string, ElementRare, ElementBindingObserver);
    ElementData _data;
    ElementRare? _rare => _data.Value as ElementRare;
    ElementRare Rare => _rare ?? ExpandData();

    ElementRare ExpandData()
    {
        var rare = new ElementRare();
        if (_data.Value is string value)
        {
            if ((_elemFlags & ElemFlagInlineStyle) != 0) rare.InlineStyle = value;
            else rare.Id = value;
        }
        else if (_data.Value is ElementBindingObserver head)
            rare.Bindings = head;
        _data = rare;
        _elemFlags &= unchecked((byte)~ElemFlagInlineStyle);
        return rare;
    }

    sealed class ElementRare
    {
        public string? Id;
        public AttributeMap? Attributes;
        public string[]? Parts;
        public string? InlineStyle;
        public string? Scope;
        public ulong ScopeBit;
        public List<KeyValuePair<string, string>>? StyleOverrides;
        public string? EffectiveStyle;
        public string? CachedDynamicInlineText;
        public AwAUI.Css.CssInlineStyle? CachedDynamicInlineStyle;
        public AttributeMap? AttributeOverrides;
        public List<Element>? ElementChildren;
        public List<Element>? DirtyBranches;
        public PseudoStates ForcedStates;
        public Element? InvalidatedBy;
        public string? InvalidatedByProperty;
        public Role Role;
        public string? AriaLabel;
        public int? TabIndex;
        public HandlerStore Handlers;
        public List<GestureRecognizer>? GestureRecognizers;
        public BackgroundImageSet? BackgroundImages;
        public ScrollController? Scroll;
        public bool ScrollFromNode;
        public ITextInputClient? CustomTextInputClient;
        public ElementBindingObserver? Bindings;
        public VisualBindingObserver? VisualBinding;
        public VisualProps VisualOverride;
        public bool HasVisualOverride;
    }

    internal ref HandlerStore HandlersRef => ref Rare.Handlers;

    /// <summary><c>background-image</c> 中 <c>url()</c> 图层在图片缓存中的登记（绘制时按需创建，移出树时释放）。</summary>
    internal BackgroundImageSet? BackgroundImages
    {
        get => _rare?.BackgroundImages;
        set { if (_rare is not null || value is not null) Rare.BackgroundImages = value; }
    }

    public Element(string tag)
    {
        _tag = tag ?? throw new ArgumentNullException(nameof(tag));
        UniqueId = Interlocked.Increment(ref s_nextId);
        var t = GetType();
        if (t == typeof(Element) || t == typeof(TextElement) || t == typeof(SvgElement))
            _elemFlags |= ElemFlagShareablePlainType;
        else if (this is ButtonElement)
            _elemFlags |= ElemFlagIsButtonType;
        else if (this is TextNodeElement)
            _elemFlags |= ElemFlagIsTextNode;
        if (this is ReplacedElement || MayHaveTagPresentationalHint(_tag))
            _elemFlags |= ElemFlagMayHavePresentationalHint;
    }

    static bool MayHaveTagPresentationalHint(string tag)
    {
        if (tag.Length < 2 || tag.Length > 8) return false;
        char c0 = (char)(tag[0] | 0x20);
        return c0 switch
        {
            'o' => tag.Equals("ol", StringComparison.OrdinalIgnoreCase),
            'l' => tag.Equals("li", StringComparison.OrdinalIgnoreCase),
            'c' => tag.Equals("col", StringComparison.OrdinalIgnoreCase) || tag.Equals("colgroup", StringComparison.OrdinalIgnoreCase),
            't' => tag.Equals("table", StringComparison.OrdinalIgnoreCase) || tag.Equals("td", StringComparison.OrdinalIgnoreCase)
                || tag.Equals("th", StringComparison.OrdinalIgnoreCase) || tag.Equals("tr", StringComparison.OrdinalIgnoreCase)
                || tag.Equals("thead", StringComparison.OrdinalIgnoreCase) || tag.Equals("tbody", StringComparison.OrdinalIgnoreCase)
                || tag.Equals("tfoot", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    internal bool MayHavePresentationalHint
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_elemFlags & ElemFlagMayHavePresentationalHint) != 0;
    }

    // ------------------------------------------------------------ 身份

    /// <summary>元素类型名，CSS 类型选择器匹配它（<c>div</c>、<c>text</c>、<c>button</c> ...；文本节点为 <c>#text</c>）。</summary>
    public string Tag => _tag;

    /// <summary>进程内唯一、稳定的数字标识，供 DevTools 引用元素。</summary>
    public long UniqueId { get; }

    public string? Id => _data.Value is string s ? ((_elemFlags & ElemFlagInlineStyle) == 0 ? s : null) : _rare?.Id;
    string? BaseInlineStyle => _data.Value is string s ? ((_elemFlags & ElemFlagInlineStyle) != 0 ? s : null) : _rare?.InlineStyle;

    /// <summary>class 列表（无重复，保持书写顺序）。</summary>
    public IReadOnlyList<string> Classes => _classes;

    /// <summary>内部直接访问共享 class 数组，避免热路径上的接口派发。</summary>
    internal string[] ClassArray => _classes;

    /// <summary>class 的规范化文本（空格分隔）。</summary>
    public string ClassName => _classText;

    public bool HasClass(string name)
    {
        var c = _classes;
        for (int i = 0; i < c.Length; i++)
            if (string.Equals(c[i], name, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>
    /// 内联样式的声明文本：节点的 <c>Style</c> 文本，其后接上 <see cref="SetStyleOverride"/> 设置的运行时覆盖（因此覆盖在级联中胜出）。
    /// </summary>
    public string? InlineStyle => _rare is { StyleOverrides: not null } r ? r.EffectiveStyle : BaseInlineStyle;

    /// <summary>当前是否存在运行时样式覆盖（<see cref="SetStyleOverride"/>）；供管线将动态覆写与全局静态内联样式缓存隔离（design/39 P0）。</summary>
    internal bool HasStyleOverrides => _rare?.StyleOverrides is { Count: > 0 };

    /// <summary>本元素的内联样式是否曾动态改写（动画/进度条/电平表等）；为 true 时不写入全局 2048 槽静态缓存，避免字典抖动与跨代晋升。</summary>
    internal bool IsDynamicInlineStyle => (_elemFlags & ElemFlagDynamicInlineStyle) != 0 || HasStyleOverrides;

    internal bool TryGetCachedDynamicInlineStyle(string text, out AwAUI.Css.CssInlineStyle? style)
    {
        if (_rare is { } r && r.CachedDynamicInlineStyle is not null && string.Equals(r.CachedDynamicInlineText, text, StringComparison.Ordinal))
        {
            style = r.CachedDynamicInlineStyle;
            return true;
        }
        style = null;
        return false;
    }

    internal void SetCachedDynamicInlineStyle(string text, AwAUI.Css.CssInlineStyle style)
    {
        var r = Rare;
        r.CachedDynamicInlineText = text;
        r.CachedDynamicInlineStyle = style;
    }

    /// <summary>作用域样式标记；作为一个值为空串的属性对 CSS 可见。</summary>
    public string? Scope => _rare?.Scope;

    /// <summary>自定义属性（不含反射到属性的内建字段）。</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Attributes
    {
        get
        {
            if (_rare is not { } r) return Array.Empty<KeyValuePair<string, string>>();
            if (r.AttributeOverrides is null)
                return (IReadOnlyList<KeyValuePair<string, string>>?)r.Attributes ?? Array.Empty<KeyValuePair<string, string>>();
            // 有运行时覆盖：节点属性按位置替换为覆盖值，其余覆盖接在后面
            var merged = new AttributeMap(r.Attributes);
            foreach (var kv in r.AttributeOverrides) merged[kv.Key] = kv.Value;
            return merged;
        }
    }

    /// <summary>
    /// 属性值（CSS 属性选择器使用）：自定义属性优先，然后是内建字段的反射（<c>id</c>、<c>class</c>、<c>role</c>、
    /// <c>aria-label</c>、<c>tabindex</c>，以及各元素类型自己的属性如 <c>src</c>、<c>disabled</c>）。不存在时返回 null。
    /// </summary>
    /// <summary>零分配 O(1) 检查元素自身是否设置了指定自定义属性（不走反射属性表）。</summary>
    internal bool HasCustomAttribute(string name) =>
        _rare is { } r && (r.AttributeOverrides?[name] is not null || r.Attributes?[name] is not null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string? GetAttribute(string name)
    {
        if (_rare is { } r)
        {
            var v = r.AttributeOverrides?[name] ?? r.Attributes?[name];
            if (v is not null) return v;
            if (r.Scope is not null && string.Equals(name, r.Scope, StringComparison.Ordinal)) return "";
        }
        return GetReflectedAttribute(ToLowerAscii(name));
    }

    static readonly ulong s_idBit = AwAUI.Css.Selectors.StyleElement.AttributeNameBit("id"),
        s_classBit = AwAUI.Css.Selectors.StyleElement.AttributeNameBit("class"),
        s_styleBit = AwAUI.Css.Selectors.StyleElement.AttributeNameBit("style"),
        s_roleBit = AwAUI.Css.Selectors.StyleElement.AttributeNameBit("role"),
        s_ariaLabelBit = AwAUI.Css.Selectors.StyleElement.AttributeNameBit("aria-label"),
        s_tabIndexBit = AwAUI.Css.Selectors.StyleElement.AttributeNameBit("tabindex"),
        s_disabledBit = AwAUI.Css.Selectors.StyleElement.AttributeNameBit("disabled"),
        s_nonShareableAttrBits = s_idBit | s_classBit | s_styleBit | s_disabledBit
            | AwAUI.Css.Selectors.StyleElement.AttributeNameBit("dir")
            | AwAUI.Css.Selectors.StyleElement.AttributeNameBit("lang")
            | AwAUI.Css.Selectors.StyleElement.AttributeNameBit("part");

    /// <summary>
    /// <see cref="GetAttribute"/> 可能返回非 null 的属性名指纹（<c>StyleElement.AttributeNameFilter</c>）：自定义属性、作用域标记与反射的内建字段。
    /// 必须无假阴性，因此只有反射集合已知的类型（<see cref="Element"/>、<see cref="TextElement"/>、<see cref="SvgElement"/> 与 <see cref="ButtonElement"/>）
    /// 给出精确指纹，其余重写了 <see cref="GetReflectedAttribute"/> 的类型一律返回全 1。
    /// 修改这些类型的 <see cref="GetReflectedAttribute"/> 时必须同步这里。
    /// </summary>
    internal ulong AttributeNameFilter
    {
        get
        {
            ulong m;
            if ((_elemFlags & ElemFlagShareablePlainType) != 0) m = 0;
            else if ((_elemFlags & ElemFlagIsButtonType) != 0) m = IsDisabled ? s_disabledBit : 0;
            else return ulong.MaxValue;
            if (_classes.Length != 0) m |= s_classBit;
            var data = _data.Value;
            if (data is null or ElementBindingObserver) return m;
            if (data is string) return m | ((_elemFlags & ElemFlagInlineStyle) != 0 ? s_styleBit : s_idBit);
            var r = (ElementRare)data;
            if (r.Id is not null) m |= s_idBit;
            if (r.InlineStyle is not null) m |= s_styleBit;
            if (r.Role != Role.None) m |= s_roleBit;
            if (r.AriaLabel is not null) m |= s_ariaLabelBit;
            if (r.TabIndex is not null) m |= s_tabIndexBit;
            if (r.Scope is not null) m |= r.ScopeBit;
            if (r.Attributes is not null) m |= r.Attributes.NameFilter;
            if (r.AttributeOverrides is not null) m |= r.AttributeOverrides.NameFilter;
            return m;
        }
    }

    /// <summary>属性名按 ASCII 大小写不敏感：已是小写（选择器匹配中的常见情况）时不分配。</summary>
    static string ToLowerAscii(string name)
    {
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c >= 'A' && c <= 'Z') return name.ToLowerInvariant();
        }
        return name;
    }

    /// <summary>派生类型反射自身字段为属性；<paramref name="name"/> 已转为小写。</summary>
    protected virtual string? GetReflectedAttribute(string name)
    {
        switch (name)
        {
            case "id": return Id;
            case "class": return _classes.Length == 0 ? null : _classText;
            case "style": return BaseInlineStyle;
            case "role": return _rare is { Role: not Role.None } rr ? RoleNames.Get(rr.Role) : null;
            case "aria-label": return _rare?.AriaLabel;
            case "tabindex": return _rare?.TabIndex?.ToString(System.Globalization.CultureInfo.InvariantCulture);
            default: return null;
        }
    }

    /// <summary>普通元素、文本元素或未禁用按钮且无任何影响 CSS 选择器的非 class 属性（事件处理器、手势、滚动控制器等不影响选择器）。</summary>
    internal bool IsPlainForStyleSharing
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => IsShareableElementType && _data.Value is not string && (_rare is null || HasNoCssAttributes(_rare, allowScope: false));
    }

    /// <summary>
    /// 可参与预匹配样式共享：允许携带 <c>.awaui</c> 作用域标记以及少量非特殊属性（如 <c>data-slot</c>、<c>type</c>、<c>role</c>、<c>aria-*</c>、<c>tabindex</c>），
    /// 这些属性会在共享键里精确哈希并逐项比较。
    /// </summary>
    internal bool CanPreMatchShare
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => IsShareableElementType && _data.Value is not string && (_rare is null || CanPreMatchShareRare(_rare));
    }

    internal void GetStyleSharingExtras(
        out IReadOnlyList<KeyValuePair<string, string>>? attributes,
        out int role,
        out string? ariaLabel,
        out int? tabIndex)
    {
        if (_rare is not { } r)
        {
            attributes = null;
            role = 0;
            ariaLabel = null;
            tabIndex = null;
            return;
        }
        attributes = r.Attributes is { Count: > 0 } a ? a : null;
        role = (int)r.Role;
        ariaLabel = r.AriaLabel;
        tabIndex = r.TabIndex;
    }

    bool IsShareableElementType
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_elemFlags & ElemFlagShareablePlainType) != 0
            || ((_elemFlags & ElemFlagIsButtonType) != 0 && !IsDisabled);
    }

    static bool CanPreMatchShareRare(ElementRare r)
    {
        if (r.Id is not null || r.InlineStyle is not null || r.StyleOverrides is not null
            || (r.AttributeOverrides is not null && r.AttributeOverrides.Count > 0))
            return false;
        if (r.Attributes is { Count: > 0 } attrs)
        {
            if (attrs.Count > 8) return false;
            if ((attrs.NameFilter & s_nonShareableAttrBits) == 0) return true;
            for (int i = 0; i < attrs.Count; i++)
            {
                var k = attrs[i].Key;
                // 排除影响继承方向/语言、::part() 或反射覆盖的特殊属性
                if (string.Equals(k, "dir", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(k, "lang", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(k, "part", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(k, "style", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(k, "id", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(k, "class", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(k, "disabled", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        return true;
    }

    static bool HasNoCssAttributes(ElementRare r, bool allowScope) =>
        r.Id is null
        && r.InlineStyle is null
        && r.StyleOverrides is null
        && (allowScope || r.Scope is null)
        && (r.Attributes is null || r.Attributes.Count == 0)
        && (r.AttributeOverrides is null || r.AttributeOverrides.Count == 0)
        && r.Role == Role.None
        && r.AriaLabel is null
        && r.TabIndex is null;

    /// <summary>作为组件部件暴露的名称（<c>part</c> 属性，空白分隔），供 <c>::part()</c> 使用。</summary>
    public IReadOnlyList<string> Parts
    {
        get
        {
            if (_rare is not { } r) return Array.Empty<string>();
            if (r.Parts is not null) return r.Parts;
            var text = r.Attributes?["part"];
            r.Parts = string.IsNullOrWhiteSpace(text)
                ? Array.Empty<string>()
                : new ClassValue(text).Split();
            return r.Parts;
        }
    }

    /// <summary>创建本元素的组件（即产出它的 <c>Build()</c> 所属组件），供 DevTools 跳转。根元素为 null。</summary>
    public Component? Owner => _owner;

    /// <summary>所属的 UI 根；未挂到树上时为 null。</summary>
    public UIRoot? Root => _root;

    public bool IsAttached => _root is not null;

    /// <summary>是否为纯文本节点（<see cref="TextNodeElement"/>）。构造时确定，帧管线的每个遍历都会读它，所以不用虚属性。</summary>
    public bool IsTextNode => (_elemFlags & ElemFlagIsTextNode) != 0;

    // ------------------------------------------------------------ 树结构

    public Element? Parent => _parent;

    /// <summary>全部子节点（含文本节点）。</summary>
    public IReadOnlyList<Element> Children => _children;

    public int ChildCount => _children.Count;

    public Element? FirstChild => _children.Count == 0 ? null : _children[0];

    public Element? LastChild => _children.Count == 0 ? null : _children[_children.Count - 1];

    /// <summary>在父节点全部子节点中的 0 基位置；无父节点时为 -1。</summary>
    public int IndexInParent
    {
        get
        {
            if (_parent is null) return -1;
            _parent.EnsureIndices();
            return _index;
        }
    }

    public Element? PreviousSibling
    {
        get
        {
            var p = _parent;
            if (p is null) return null;
            p.EnsureIndices();
            return _index > 0 ? p._children[_index - 1] : null;
        }
    }

    public Element? NextSibling
    {
        get
        {
            var p = _parent;
            if (p is null) return null;
            p.EnsureIndices();
            return _index + 1 < p._children.Count ? p._children[_index + 1] : null;
        }
    }

    /// <summary>前一个元素兄弟（跳过文本节点），O(1)。</summary>
    public Element? PreviousElementSibling
    {
        get
        {
            var p = _parent;
            if (p is null) return null;
            p.EnsureIndices();
            if (_elementIndex < 0) return ScanElementSibling(-1);
            var list = p.ElementChildrenList;
            return _elementIndex > 0 ? list[_elementIndex - 1] : null;
        }
    }

    /// <summary>后一个元素兄弟（跳过文本节点），O(1)。</summary>
    public Element? NextElementSibling
    {
        get
        {
            var p = _parent;
            if (p is null) return null;
            p.EnsureIndices();
            if (_elementIndex < 0) return ScanElementSibling(1);
            var list = p.ElementChildrenList;
            return _elementIndex + 1 < list.Count ? list[_elementIndex + 1] : null;
        }
    }

    Element? ScanElementSibling(int step)
    {
        var list = _parent!._children;
        for (int i = _index + step; i >= 0 && i < list.Count; i += step)
            if (!list[i].IsTextNode) return list[i];
        return null;
    }

    /// <summary>在元素兄弟（不含文本节点）中的 1 基位置（<c>:nth-child</c>）；文本节点或无父节点时为 0。</summary>
    public int GetChildIndex()
    {
        var p = _parent;
        if (p is null || IsTextNode) return 0;
        p.EnsureIndices();
        return _elementIndex + 1;
    }

    /// <summary>从末尾数起的 1 基位置（<c>:nth-last-child</c>）。</summary>
    public int GetChildIndexFromEnd()
    {
        var p = _parent;
        if (p is null || IsTextNode) return 0;
        p.EnsureIndices();
        return p.ElementChildrenList.Count - _elementIndex;
    }

    List<Element> ElementChildrenList => _hasTextChildren ? _rare!.ElementChildren! : _children;

    /// <summary>元素子节点（不含文本节点）。</summary>
    public IReadOnlyList<Element> ElementChildren
    {
        get
        {
            EnsureIndices();
            return ElementChildrenList;
        }
    }

    void EnsureIndices()
    {
        if (_indicesValid) return;
        var children = _children;
        bool hasText = false;
        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            c._index = i;
            if (c.IsTextNode)
            {
                hasText = true;
                c._elementIndex = -1;
            }
            else
            {
                c._elementIndex = i;
            }
        }
        if (hasText)
        {
            var elems = Rare.ElementChildren;
            if (elems is null) Rare.ElementChildren = elems = new List<Element>(children.Count);
            else elems.Clear();
            for (int i = 0; i < children.Count; i++)
            {
                var c = children[i];
                if (!c.IsTextNode)
                {
                    c._elementIndex = elems.Count;
                    elems.Add(c);
                }
            }
            _hasTextChildren = true;
        }
        else
        {
            if (_hasTextChildren)
            {
                _rare?.ElementChildren?.Clear();
                _hasTextChildren = false;
            }
        }
        _indicesValid = true;
    }

    /// <summary><c>:empty</c>：没有元素子节点，也没有非空文本。</summary>
    public virtual bool IsEmpty
    {
        get
        {
            var children = _children;
            for (int i = 0; i < children.Count; i++)
            {
                var c = children[i];
                if (!c.IsTextNode || ((TextNodeElement)c).Text.Length > 0) return false;
            }
            return true;
        }
    }

    /// <summary>是否为祖先（或自身）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool IsInclusiveAncestorOf(Element? other)
    {
        for (var e = other; e is not null; e = e._parent)
            if (ReferenceEquals(e, this)) return true;
        return false;
    }

    /// <summary>
    /// 文本内容（DOM <c>textContent</c>）：按树序拼接子树中所有文本节点与 <see cref="TextElement.Content"/>。
    /// </summary>
    public string TextContent
    {
        get
        {
            var sb = new StringBuilder();
            AppendText(this, sb);
            return sb.ToString();
        }
    }

    static void AppendText(Element root, StringBuilder sb)
    {
        // 显式栈，避免深树递归
        var stack = new Stack<(Element, int)>();
        stack.Push((root, -1));
        while (stack.Count > 0)
        {
            var (e, i) = stack.Pop();
            if (i < 0)
            {
                if (e is TextNodeElement t) { sb.Append(t.Text); continue; }
                if (e is TextElement te && te.Content is not null) sb.Append(te.Content);
                i = 0;
            }
            if (i < e._children.Count)
            {
                stack.Push((e, i + 1));
                stack.Push((e._children[i], -1));
            }
        }
    }

    // ------------------------------------------------------------ 状态

    /// <summary>当前伪状态（含 DevTools 强制的状态）。</summary>
    public PseudoStates States => _rare is { } r ? _states | r.ForcedStates : _states;

    /// <summary>DevTools 强制的伪状态（<c>:hover</c> 等），与真实状态合并。</summary>
    public PseudoStates ForcedStates
    {
        get => _rare is { } r ? r.ForcedStates : PseudoStates.None;
        set
        {
            var cur = ForcedStates;
            if (cur == value) return;
            var old = States;
            Rare.ForcedStates = value;
            OnStatesChanged(old);
        }
    }

    internal PseudoStates RealStates => _states;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SetState(PseudoStates state, bool on)
    {
        var next = on ? _states | state : _states & ~state;
        if (next == _states) return;
        var old = States;
        _states = next;
        if (old != States) OnStatesChanged(old);
    }

    void OnStatesChanged(PseudoStates old)
    {
        // 样式表没有针对本元素引用变化的状态时（例如只有 button:hover，而本元素是悬停链上的 div），自身样式不变
        if (_root is null || _root.PseudoStatesAffectStyle(this, old ^ States)) MarkDirty(ElementDirtyFlags.Style);
        _root?.NotifyPseudoStatesChanged(this, old);
    }

    /// <summary>是否处于禁用状态。</summary>
    public bool IsDisabled => (_states & PseudoStates.Disabled) != 0;

    /// <summary>该元素能否被禁用（决定 <c>:enabled</c> 是否可能匹配）。</summary>
    public virtual bool CanBeDisabled => false;

    /// <summary>是否允许从本元素发起声明式拖动（HTML <c>draggable="true"</c>，默认 false）。</summary>
    public bool Draggable => DraggableState == true;

    internal bool? DraggableState => ParseDraggable(GetAttribute("draggable"));

    internal static bool? ParseDraggable(string? value)
    {
        if (value is null) return null;
        var trimmed = value.AsSpan().Trim();
        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    /// <summary>
    /// 从本元素开始一次拖动（design/04「拖放」）。应在指针按下 / 移动的处理器中调用（例如
    /// <c>e.CurrentTarget.StartDragAsync(data, DragDropEffects.Copy)</c>），指针必须仍按着。
    /// <para>
    /// 窗口提供 <see cref="DragSource"/> 特性时交给平台做跨应用拖动；否则框架在窗口内维护一次拖动会话：
    /// 指针移动时按命中结果派发 <c>dragenter / dragover / dragleave</c>，抬起时派发 <c>drop</c>，
    /// Escape、指针取消或窗口失焦时取消并在最后的目标链上派发 <c>dragleave</c>。
    /// </para>
    /// </summary>
    /// <param name="data">拖动的数据。</param>
    /// <param name="allowedEffects">源允许的效果；目标从中选择一个（通常是 <see cref="DragDropEffects.Copy"/>）。</param>
    /// <returns>目标最终执行的效果；取消或被拒绝时为 <see cref="DragDropEffects.None"/>。</returns>
    public Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects = DragDropEffects.Copy) =>
        StartDragAsync(data, allowedEffects, visual: null);

    /// <summary>
    /// 从本元素开始一次带可选拖动预览图（<see cref="DragVisual"/>）的拖动（#287）。
    /// 平台支持时由原生拖动会话呈现预览图，应用内回退会话则在覆盖层随指针绘制预览图。
    /// </summary>
    public Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        return _root is null ? CompletedNone : _root.Input.StartDrag(this, data, allowedEffects, visual);
    }

    static readonly Task<DragDropEffects> CompletedNone = Task.FromResult(DragDropEffects.None);

    /// <summary>只在当前窗口派发拖放，不向系统导出数据。适合列表重排等局部操作。</summary>
    public Task<DragDropEffects> StartLocalDragAsync(DataTransfer data, DragDropEffects allowedEffects = DragDropEffects.Move,
        DragVisual? visual = null, Action<Point>? onUnhandledDrop = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        return _root is null ? CompletedNone : _root.Input.StartInProcessDrag(this, data, allowedEffects, visual, onUnhandledDrop);
    }

    // ------------------------------------------------------------ 无障碍与焦点

    public Role Role => _rare is { } r ? r.Role : Role.None;

    public string? AriaLabel => _rare?.AriaLabel;

    public int? TabIndex => _rare?.TabIndex;

    /// <summary>未指定 TabIndex 时是否默认可聚焦（按钮、输入框）。</summary>
    public virtual bool IsFocusableByDefault => false;

    /// <summary>
    /// 自身或任一祖先带 HTML <c>inert</c> 属性：整棵子树不可聚焦、不参与 Tab 顺序
    /// （用于过渡期间仍挂载的退出内容；<c>pointer-events</c> 等交互屏蔽由使用者自行处理）。
    /// </summary>
    public bool IsInert
    {
        get
        {
            for (var current = this; current is not null; current = current.Parent)
                if (current.GetAttribute("inert") is not null) return true;
            return false;
        }
    }

    /// <summary>当前能否获得焦点：已挂载、未禁用、且有 TabIndex 或默认可聚焦。</summary>
    public bool IsFocusable
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        get => _root is not null && !IsDisabled && !IsTextNode && !IsInert && (TabIndex.HasValue || IsFocusableByDefault);
    }

    /// <summary>是否参与 Tab 顺序（可聚焦且 TabIndex 不为负）。</summary>
    public bool IsTabStop => IsFocusable && (TabIndex ?? 0) >= 0;

    public bool IsFocused => _root is not null && ReferenceEquals(_root.FocusManager.FocusedElement, this);

    /// <summary>以程序方式聚焦本元素；不可聚焦时返回 false。</summary>
    public bool Focus() => _root is not null && _root.FocusManager.Focus(this, FocusOrigin.Programmatic);

    /// <summary>
    /// 按选项聚焦本元素（DOM 的 <c>focus(options)</c>）：<see cref="FocusOptions.PreventScroll"/> 不把它滚动到可见，
    /// <see cref="FocusOptions.SelectText"/> 聚焦输入框后全选（Radix 的 <c>focus({ select: true })</c>）。不可聚焦时返回 false。
    /// </summary>
    public bool Focus(FocusOptions options) => _root is not null && _root.FocusManager.Focus(this, options);

    /// <summary>若本元素持有焦点则移除焦点。</summary>
    public void Blur()
    {
        if (IsFocused) _root!.FocusManager.ClearFocus();
    }

    /// <summary>
    /// 是否被渲染：已挂载，且自身与祖先的计算样式都不是 <c>display: none</c>。根没有帧管线时，已挂载即视为渲染；
    /// 有帧管线但还没经过样式阶段（本帧新插入、尚未布局）的元素返回 false——需要可见性的逻辑应在
    /// <see cref="UIRoot.LayoutCompleted"/> / <see cref="UIRoot.RequestAfterLayout"/> 中判断。文本节点看父元素。
    /// </summary>
    public bool IsRendered
    {
        get
        {
            var root = _root;
            if (root is null) return false;
            if (root.Pipeline is not RenderPipeline) return true;
            for (var e = IsTextNode ? _parent : this; e is not null; e = e._parent)
            {
                var s = e.Render?.Style;
                if (s is null || s.Display == AwAUI.Css.Values.CssDisplay.None) return false;
            }
            return true;
        }
    }

    /// <summary>是否可见：<see cref="IsRendered"/>，且计算样式的 <c>visibility</c> 为 visible（没有帧管线时等于 <see cref="IsRendered"/>）。</summary>
    public bool IsVisible
    {
        get
        {
            if (!IsRendered) return false;
            var e = IsTextNode ? _parent : this;
            var s = e?.Render?.Style;
            return s is null || s.Visibility == AwAUI.Css.Values.CssVisibility.Visible;
        }
    }

    // ------------------------------------------------------------ 指针捕获

    /// <summary>捕获指针：此后该指针的事件都派发给本元素，直到抬起或释放。</summary>
    public void SetPointerCapture(long pointerId) => _root?.Input.SetCapture(pointerId, this);

    public void ReleasePointerCapture(long pointerId) => _root?.Input.ReleaseCapture(pointerId, this);

    public bool HasPointerCapture(long pointerId) => _root is not null && ReferenceEquals(_root.Input.GetCapture(pointerId), this);

    // ------------------------------------------------------------ 手势识别器（design/21）

    /// <summary>挂在本元素上的手势识别器（按添加顺序；一次按下时沿途收集，内层优先入场）。</summary>
    public IReadOnlyList<GestureRecognizer> GestureRecognizers =>
        (IReadOnlyList<GestureRecognizer>?)_rare?.GestureRecognizers ?? Array.Empty<GestureRecognizer>();

    /// <summary>挂上一个手势识别器。识别器只能属于一个元素；重复挂到同一元素被忽略。</summary>
    public void AddGestureRecognizer(GestureRecognizer recognizer)
    {
        if (recognizer is null) throw new ArgumentNullException(nameof(recognizer));
        if (recognizer.Target is { } existing && !ReferenceEquals(existing, this))
            throw new InvalidOperationException("识别器已属于另一个元素。");
        var list = Rare.GestureRecognizers ??= new List<GestureRecognizer>();
        if (list.Contains(recognizer)) return;
        recognizer.Target = this;
        list.Add(recognizer);
    }

    /// <summary>移除手势识别器；返回是否确实移除了。已入场（进行中）的识别器不受影响，下一次按下起不再入场。</summary>
    public bool RemoveGestureRecognizer(GestureRecognizer recognizer)
    {
        if (recognizer is null) throw new ArgumentNullException(nameof(recognizer));
        var list = _rare?.GestureRecognizers;
        if (list is null || !list.Remove(recognizer)) return false;
        if (ReferenceEquals(recognizer.Target, this)) recognizer.Target = null;
        return true;
    }

    /// <summary>移除全部手势识别器。</summary>
    public void ClearGestureRecognizers()
    {
        var list = _rare?.GestureRecognizers;
        if (list is null) return;
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i].Target, this)) list[i].Target = null;
        list.Clear();
    }

    // ------------------------------------------------------------ 样式与布局结果（由帧管线写入）

    /// <summary>
    /// 计算样式（CSS 级联结果）。由 <see cref="RenderPipeline"/> 在样式阶段写入；尚未经过样式阶段、或没有帧管线时为 null。
    /// 文本节点没有自己的计算样式，返回父元素的。
    /// </summary>
    public AwAUI.Css.ComputedStyle? ComputedStyle => Render?.ObservableStyle();

    /// <summary>边框盒在客户区中的矩形（逻辑像素，已对齐到设备像素）。布局之前为空矩形。</summary>
    public Rect BoundingRect { get; internal set; }

    /// <summary>
    /// 边框盒在窗口客户区中的矩形（逻辑像素，DOM 的 <c>getBoundingClientRect()</c>）：已计入所有祖先滚动容器的偏移，
    /// fixed 定位的元素不随滚动移动。在 <see cref="UIRoot.LayoutCompleted"/> 中读取得到本帧的布局结果。
    /// <para>
    /// 计入自身与祖先的 CSS 变换（<c>transform / translate / scale / rotate</c>，<see cref="RenderPipeline.GetTransformedBounds"/>）：
    /// 结果是变换后的轴对齐包围盒，与浏览器相同。需要未变换的布局尺寸（Floating UI 中浮层的 <c>offsetWidth</c>）时用 <see cref="BoundingRect"/>。
    /// 没有帧管线时等于 <see cref="BoundingRect"/>。
    /// </para>
    /// </summary>
    public Rect GetBoundingClientRect() =>
        _root?.Pipeline is RenderPipeline pipeline && Render is not null ? pipeline.GetTransformedBounds(this) : BoundingRect;

    /// <summary>
    /// 捕获本元素在当前已呈现帧中区域的位图快照（供像素级特效如黑洞吸入、翻页、贴纸剥离、粒子消散使用）。
    /// 调用方负责释放返回的 <see cref="Graphics.Bitmap"/>；元素未挂接或不可见时返回 null。
    /// </summary>
    public Graphics.Bitmap? CaptureSnapshot(float? scale = null) => _root?.CaptureElementSnapshot(this, scale);

    /// <summary>
    /// 将本元素子树隔离渲染到离屏位图（默认透明底，不渗入父背景，可选排除子元素集合）。
    /// 调用方负责释放返回的 <see cref="Graphics.Bitmap"/>。
    /// </summary>
    public Graphics.Bitmap? CaptureSubtreeSnapshot(float? scale = null, Color? clear = null, IReadOnlySet<Element>? exclude = null) =>
        _root?.CaptureSubtreeSnapshot(this, scale, clear, exclude);

    /// <summary>
    /// 裁剪本元素的矩形（窗口坐标）：视口与沿包含块链各个裁剪溢出（<c>overflow</c> 不为 visible）的祖先的内边距盒之交，
    /// 内边距盒先经 CSS 变换映射到窗口，再取轴对齐的交集。fixed 定位的元素只受视口裁剪；absolute 跳过非定位的祖先。
    /// 根没有帧管线时返回空矩形；完全被裁掉时返回空矩形（宽高为 0）。
    /// </summary>
    public Rect GetClippingRect()
    {
        var root = _root;
        if (root?.Pipeline is not RenderPipeline pipeline) return Rect.Empty;
        var viewport = pipeline.Viewport;
        var clip = new Rect(0, 0, viewport.Width, viewport.Height);
        var cur = IsTextNode ? _parent : this;
        int guard = 0;
        while (cur is not null && guard++ < 100_000)
        {
            var cs = cur.Render?.Style;
            if (cs is null || cs.Position == AwAUI.Css.Values.CssPosition.Fixed) break;
            var next = cur._parent;
            if (cs.Position == AwAUI.Css.Values.CssPosition.Absolute)
            {
                // 包含块：最近的定位祖先（根为初始包含块）
                while (next is not null && next._parent is not null && (next.Render?.Style is not { } ns || ns.Position == AwAUI.Css.Values.CssPosition.Static))
                    next = next._parent;
            }
            if (next is null || next._parent is null) break; // 根即视口
            if (next.Render is { HasBox: true, Style: { } s } && s.Display != AwAUI.Css.Values.CssDisplay.Contents
                && (s.OverflowX != AwAUI.Css.Values.CssOverflow.Visible || s.OverflowY != AwAUI.Css.Values.CssOverflow.Visible))
            {
                clip = Intersect(clip, pipeline.ScrollViewportRect(next).TransformBounds(pipeline.GetElementTransform(next)));
            }
            cur = next;
        }
        return clip;
    }

    static Rect Intersect(Rect a, Rect b)
    {
        float l = Math.Max(a.Left, b.Left), t = Math.Max(a.Top, b.Top);
        float r = Math.Min(a.Right, b.Right), btm = Math.Min(a.Bottom, b.Bottom);
        return r > l && btm > t ? Rect.FromLTRB(l, t, r, btm) : new Rect(l, t, 0, 0);
    }

    // ------------------------------------------------------------ 文档顺序

    /// <summary>
    /// <paramref name="other"/> 相对本元素的位置（DOM 的 <c>compareDocumentPosition</c>）：<see cref="DocumentPosition.Preceding"/> 表示它在本元素之前
    /// （树序，先序遍历），<see cref="DocumentPosition.Contains"/> 表示它是本元素的祖先（同时为 Preceding），<see cref="DocumentPosition.ContainedBy"/>
    /// 表示它是后代（同时为 Following）；不在同一棵树时为 <see cref="DocumentPosition.Disconnected"/> 加上一个稳定的前后关系。同一元素返回 None。
    /// 覆盖层（Portal）中的元素在树序上位于全部常规内容之后。O(深度)。
    /// </summary>
    public DocumentPosition CompareDocumentPosition(Element other)
    {
        if (other is null) throw new ArgumentNullException(nameof(other));
        if (ReferenceEquals(this, other)) return DocumentPosition.None;
        var mine = new List<Element>();
        var theirs = new List<Element>();
        for (var e = this; e is not null; e = e._parent) mine.Add(e);
        for (var e = other; e is not null; e = e._parent) theirs.Add(e);
        if (!ReferenceEquals(mine[mine.Count - 1], theirs[theirs.Count - 1]))
        {
            var top = mine[mine.Count - 1].UniqueId < theirs[theirs.Count - 1].UniqueId ? DocumentPosition.Following : DocumentPosition.Preceding;
            return DocumentPosition.Disconnected | top;
        }
        // 自根向下找到分叉点
        int i = mine.Count - 1, j = theirs.Count - 1;
        while (i >= 0 && j >= 0 && ReferenceEquals(mine[i], theirs[j]))
        {
            i--;
            j--;
        }
        if (j < 0) return DocumentPosition.Contains | DocumentPosition.Preceding;   // other 是本元素的祖先
        if (i < 0) return DocumentPosition.ContainedBy | DocumentPosition.Following; // other 是后代
        return theirs[j].IndexInParent < mine[i].IndexInParent ? DocumentPosition.Preceding : DocumentPosition.Following;
    }

    /// <summary>树序比较（排序用）：<paramref name="a"/> 在 <paramref name="b"/> 之前（含祖先在后代之前）返回负数，相同返回 0，之后返回正数。</summary>
    public static int CompareTreeOrder(Element a, Element b)
    {
        if (a is null) throw new ArgumentNullException(nameof(a));
        if (b is null) throw new ArgumentNullException(nameof(b));
        if (ReferenceEquals(a, b)) return 0;
        return (a.CompareDocumentPosition(b) & DocumentPosition.Following) != 0 ? -1 : 1;
    }

    // ------------------------------------------------------------ 滚动

    internal ScrollController? _scroll
    {
        get => _rare?.Scroll;
        set { if (_rare is not null || value is not null) Rare.Scroll = value; }
    }

    bool _scrollFromNode
    {
        get => _rare is { } r && r.ScrollFromNode;
        set { if (_rare is not null || value) Rare.ScrollFromNode = value; }
    }

    /// <summary>
    /// 本元素作为滚动容器的控制器（design/21）：节点上指定了 <c>ScrollController</c> 时是它，否则按需创建。
    /// 只有 <c>overflow</c> 不为 visible / clip 的元素（以及根元素，即视口）真正滚动；其他元素的控制器保持偏移 0、内容尺寸 0。
    /// </summary>
    public ScrollController ScrollController
    {
        get
        {
            if (_scroll is null)
            {
                _scroll = new ScrollController();
                _scroll.Attach(this);
            }
            return _scroll;
        }
    }

    /// <summary>
    /// 最近的滚动容器祖先的控制器（不含自身；根元素即视口总是滚动容器）。没有帧管线或还没有计算样式时返回根元素的控制器。
    /// 浮层据此知道锚点随哪个容器滚动。
    /// </summary>
    public ScrollController? GetScrollContainer()
    {
        if (_root is null) return null;
        for (var e = _parent; e is not null; e = e._parent)
            if (e._parent is null || RenderPipeline.ScrollAxes(e) != 0) return e.ScrollController;
        return null;
    }

    /// <summary>
    /// 自定义文本输入客户端（IME 接入点）：供非 <see cref="InputElement"/> 的自绘编辑控件（如代码编辑器）在获得焦点时
    /// 挂接到平台 <see cref="TextInputMethod"/>。焦点位于本元素上时更换该属性会立即切换平台输入法客户端。
    /// </summary>
    public ITextInputClient? CustomTextInputClient
    {
        get => _rare?.CustomTextInputClient;
        set
        {
            if (ReferenceEquals(_rare?.CustomTextInputClient, value)) return;
            if (_rare is not null || value is not null) Rare.CustomTextInputClient = value;
            _root?.Input.OnCustomTextInputClientChanged(this);
        }
    }

    /// <summary>通知平台输入法当前自定义客户端的选区、组合状态或光标矩形已变化。</summary>
    public void NotifyTextInputStateChanged() => _root?.Input.NotifyCustomTextInputStateChanged(this);

    /// <summary>通知平台输入法放弃当前自定义客户端进行中的组合（例如以程序方式替换了文档内容）。</summary>
    public void ResetTextInputComposition() => _root?.Input.ResetCustomTextInputComposition(this);

    /// <summary>
    /// 协调器写入节点上的控制器：换成新的控制器时，未用过的新控制器接过当前的滚动位置。
    /// <para>
    /// 已施加到几何上的偏移与视口 / 内容度量属于元素（几何是按它们算的），总是由新控制器接过：只平移子树的滚动帧按「已施加的偏移」
    /// 判断要不要重新平移，度量决定能不能滚动。控制器从别的元素移过来时，那个元素换上一个新控制器，同样接过它自己的几何状态。
    /// </para>
    /// </summary>
    internal void SetScrollController(ScrollController? controller)
    {
        if (controller is null)
        {
            if (!_scrollFromNode) return;
            _scrollFromNode = false;
            var old = _scroll;
            if (old is null) return;
            // 节点不再指定控制器：换回元素自己的控制器，位置保留
            var own = new ScrollController();
            own.Attach(this);
            CopyScrollState(old, own);
            old.Detach();
            _scroll = own;
            return;
        }
        _scrollFromNode = true;
        if (ReferenceEquals(_scroll, controller)) return;
        var previous = _scroll;
        bool fresh = !controller._everAttached && !controller._explicitOffset;
        // 先从原来的元素上摘下（那个元素在 DetachScrollController 中保留自己的几何状态）
        controller.Attach(this);
        if (previous is not null)
        {
            if (fresh) CopyScrollState(previous, controller);
            else
            {
                CopyGeometryState(previous, controller);
                // 自带的位置按本元素的范围钳制（不等下一次布局）
                controller._x = controller.Clamp(controller._x, 0);
                controller._y = controller.Clamp(controller._y, 1);
            }
            previous.Detach();
        }
        else
        {
            // 元素还没有控制器：几何上没有施加任何偏移，度量等下一次布局
            controller._appliedX = controller._appliedY = 0;
            controller._hasMetrics = false;
        }
        _scroll = controller;
        controller.Manager?.OffsetChanged(controller);
    }

    static void CopyScrollState(ScrollController from, ScrollController to)
    {
        to._x = from._x;
        to._y = from._y;
        to._reportedX = from._reportedX;
        to._reportedY = from._reportedY;
        CopyGeometryState(from, to);
    }

    /// <summary>元素的几何状态：已施加的偏移与度量。</summary>
    static void CopyGeometryState(ScrollController from, ScrollController to)
    {
        to._appliedX = from._appliedX;
        to._appliedY = from._appliedY;
        to._viewportW = from._viewportW;
        to._viewportH = from._viewportH;
        to._gutterW = from._gutterW;
        to._gutterH = from._gutterH;
        to._contentW = from._contentW;
        to._contentH = from._contentH;
        to._hasMetrics = from._hasMetrics;
    }

    /// <summary>
    /// 控制器被附着到别的元素：本元素换上一个新控制器（位置 0），接过几何状态，下一帧把几何平移回位置 0。
    /// </summary>
    internal void DetachScrollController(ScrollController controller)
    {
        if (!ReferenceEquals(_scroll, controller)) return;
        _scrollFromNode = false;
        var own = new ScrollController();
        own.Attach(this);
        CopyGeometryState(controller, own);
        _scroll = own;
        own.Manager?.OffsetChanged(own);
        MarkDirty(ElementDirtyFlags.Paint);
    }

    // ------------------------------------------------------------ 运行时覆盖

    /// <summary>
    /// 设置一个运行时样式声明（DOM 的 <c>element.style.setProperty</c>）：接在节点的 <c>Style</c> 之后，因此在内联样式中胜出；
    /// 组件重建写入节点样式时保留。<paramref name="value"/> 为 null 或空时移除。用于在 <see cref="UIRoot.LayoutCompleted"/> 中命令式地定位浮层
    /// （<c>left / top</c>、<c>--aw-popper-*</c> 变量），不需要重建组件。只在值变化时打样式脏标记。
    /// <para><paramref name="property"/> 必须是属性名或自定义属性名（字母、数字、<c>-</c>、<c>_</c>）；<paramref name="value"/> 不能包含 <c>; { }</c>。</para>
    /// </summary>
    public void SetStyleOverride(string property, string? value)
    {
        ValidateOverrideName(property, nameof(property));
        if (value is not null && value.Trim().Length == 0) value = null;
        if (value is not null)
        {
            if (value.Length > MaxOverrideValueLength) throw new ArgumentException("样式值过长。", nameof(value));
            if (value.IndexOfAny(s_forbiddenStyleChars) >= 0) throw new ArgumentException("样式值不能包含 ; { }。", nameof(value));
            if (!IsSelfContainedValue(value)) throw new ArgumentException("样式值的引号或括号不配对，或含有注释。", nameof(value));
        }
        var list = _rare?.StyleOverrides;
        int index = -1;
        if (list is not null)
        {
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].Key, property, StringComparison.Ordinal)) { index = i; break; }
        }
        if (value is null)
        {
            if (index < 0) return;
            list!.RemoveAt(index);
            if (list.Count == 0) _rare!.StyleOverrides = null;
        }
        else
        {
            if (index >= 0 && string.Equals(list![index].Value, value, StringComparison.Ordinal)) return;
            list ??= Rare.StyleOverrides = new List<KeyValuePair<string, string>>();
            if (list.Count >= MaxOverrides && index < 0) throw new InvalidOperationException("运行时样式覆盖过多。");
            var kv = new KeyValuePair<string, string>(property, value);
            if (index >= 0) list[index] = kv;
            else list.Add(kv);
        }
        Rare.EffectiveStyle = _rare!.StyleOverrides is null ? null : ComposeStyle();
        MarkDirty(ElementDirtyFlags.Style, "style");
        _root?.NotifyInlineStyleChanged(this);
    }

    /// <summary>
    /// 批量设置运行时样式覆盖（如主题一次性写入数十个 CSS 自定义属性）：仅在全部更新完成后拼接一次 <c>EffectiveStyle</c> 并通知管线，
    /// 避免逐项调用 <see cref="SetStyleOverride"/> 时反复拼接内联样式字符串与重复触发失效。
    /// </summary>
    public void SetStyleOverrides(ReadOnlySpan<KeyValuePair<string, string>> overrides)
    {
        if (overrides.IsEmpty) return;
        bool changed = false;
        var list = _rare?.StyleOverrides;
        for (int k = 0; k < overrides.Length; k++)
        {
            var property = overrides[k].Key;
            var value = overrides[k].Value;
            ValidateOverrideName(property, nameof(overrides));
            if (value is not null && value.Trim().Length == 0) value = null;
            if (value is not null)
            {
                if (value.Length > MaxOverrideValueLength) throw new ArgumentException("样式值过长。", nameof(overrides));
                if (value.IndexOfAny(s_forbiddenStyleChars) >= 0) throw new ArgumentException("样式值不能包含 ; { }。", nameof(overrides));
                if (!IsSelfContainedValue(value)) throw new ArgumentException("样式值的引号或括号不配对，或含有注释。", nameof(overrides));
            }
            int index = -1;
            if (list is not null)
            {
                for (int i = 0; i < list.Count; i++)
                    if (string.Equals(list[i].Key, property, StringComparison.Ordinal)) { index = i; break; }
            }
            if (value is null)
            {
                if (index < 0) continue;
                list!.RemoveAt(index);
                if (list.Count == 0) { _rare!.StyleOverrides = null; list = null; }
                changed = true;
            }
            else
            {
                if (index >= 0 && string.Equals(list![index].Value, value, StringComparison.Ordinal)) continue;
                list ??= Rare.StyleOverrides = new List<KeyValuePair<string, string>>(overrides.Length);
                if (list.Count >= MaxOverrides && index < 0) throw new InvalidOperationException("运行时样式覆盖过多。");
                var kv = new KeyValuePair<string, string>(property, value);
                if (index >= 0) list[index] = kv;
                else list.Add(kv);
                changed = true;
            }
        }
        if (!changed) return;
        Rare.EffectiveStyle = _rare!.StyleOverrides is null ? null : ComposeStyle();
        MarkDirty(ElementDirtyFlags.Style, "style");
        _root?.NotifyInlineStyleChanged(this);
    }

    /// <summary>读取 <see cref="SetStyleOverride"/> 设置的值；没有时返回 null。</summary>
    public string? GetStyleOverride(string property)
    {
        var list = _rare?.StyleOverrides;
        if (list is null || property is null) return null;
        foreach (var kv in list)
            if (string.Equals(kv.Key, property, StringComparison.Ordinal)) return kv.Value;
        return null;
    }

    /// <summary>移除全部运行时样式覆盖。</summary>
    public void ClearStyleOverrides()
    {
        if (_rare?.StyleOverrides is null) return;
        _rare.StyleOverrides = null;
        _rare.EffectiveStyle = null;
        MarkDirty(ElementDirtyFlags.Style, "style");
        _root?.NotifyInlineStyleChanged(this);
    }

    // ------------------------------------------------------------ 强类型合成层视觉覆盖（design/39 D83/D84）

    /// <summary>是否存在强类型合成层视觉覆写或视觉直绑。</summary>
    public bool HasVisualOverride => _rare is { HasVisualOverride: true };

    /// <summary>当前的强类型合成层视觉覆写；未设置时返回 <see cref="VisualProps.Identity"/>。</summary>
    public VisualProps VisualOverride => _rare is { HasVisualOverride: true } r ? r.VisualOverride : VisualProps.Identity;

    /// <summary>元素是否已绑定视觉槽、视觉直绑或视觉覆写（需在绘制期建立合成槽上下文）。</summary>
    internal bool HasVisualSlotOrOverride =>
        (_rare is { } r && (r.HasVisualOverride || r.VisualBinding is not null))
        || (Render is { HasVisualSlot: true });

    /// <summary>
    /// 设置强类型合成层视觉覆写（design/39 D83/D84）：零字符串分配、零 CSS 级联、零布局重算。
    /// 首次设置时会标脏绘制以在 <see cref="Graphics.DisplayList"/> 中嵌入 <see cref="Graphics.DrawOp.PushVisualSlot"/>；
    /// 之后所有 60–120Hz 帧均走纯合成 O(K) 快路径，不重录 DisplayList。
    /// </summary>
    public void SetVisualOverride(in VisualProps props)
    {
        var r = Rare;
        if (r.HasVisualOverride && r.VisualOverride.Equals(props)) return;
        bool firstActivation = !r.HasVisualOverride && Render is not { HasVisualSlot: true };
        r.VisualOverride = props;
        r.HasVisualOverride = true;
        if (Render is { HasVisualSlot: true })
        {
            _dirty |= ElementDirtyFlags.Composite;
            _root?.ScheduleComposite(this);
        }
        else
        {
            if (firstActivation) (_root?.Pipeline as RenderPipeline)?.OnVisualSlotActivated();
            MarkDirty(ElementDirtyFlags.Paint);
        }
    }

    /// <summary>清除强类型视觉覆写（恢复为恒等变换与不透明）；已分配合成槽时走纯合成快路径零重录归零。</summary>
    public void ClearVisualOverride()
    {
        if (_rare is not { HasVisualOverride: true } r) return;
        r.HasVisualOverride = false;
        r.VisualOverride = VisualProps.Identity;
        if (Render is { HasVisualSlot: true })
        {
            _dirty |= ElementDirtyFlags.Composite;
            _root?.ScheduleComposite(this);
        }
        else
        {
            (_root?.Pipeline as RenderPipeline)?.OnVisualSlotActivated();
            MarkDirty(ElementDirtyFlags.Paint);
        }
    }

    /// <summary>配置或移除强类型合成视觉直绑（<see cref="ElementNode.BindVisual"/>）。</summary>
    internal void SetVisualBinding(VisualBindCallback? callback)
    {
        if (callback is null)
        {
            if (_rare?.VisualBinding is not { } existing) return;
            _rare.VisualBinding = null;
            existing.Dispose();
            ClearVisualOverride();
            return;
        }
        var r = Rare;
        if (r.VisualBinding is { } cur)
        {
            cur.UpdateCallback(callback);
            return;
        }
        var obs = new VisualBindingObserver(this, callback);
        r.VisualBinding = obs;
        obs.EvaluateAndApply();
    }

    /// <summary>
    /// 设置一个运行时属性（如浮层实际方位 <c>data-side / data-align</c>）：优先于节点的同名属性，组件重建时保留；<paramref name="value"/> 为 null 时移除覆盖。
    /// 只在值变化时打样式脏标记并通知观察者。
    /// </summary>
    public void SetAttributeOverride(string name, string? value)
    {
        ValidateOverrideName(name, nameof(name));
        if (value is not null && value.Length > MaxOverrideValueLength) throw new ArgumentException("属性值过长。", nameof(value));
        var old = GetAttribute(name);
        var map = _rare?.AttributeOverrides;
        if (value is null)
        {
            if (map is null || !map.Contains(name)) return;
            map[name] = null;
            if (map.Count == 0) _rare!.AttributeOverrides = null;
        }
        else
        {
            if (map is not null && string.Equals(map[name], value, StringComparison.Ordinal)) return;
            map ??= Rare.AttributeOverrides = new AttributeMap();
            if (map.Count >= MaxOverrides && !map.Contains(name)) throw new InvalidOperationException("运行时属性覆盖过多。");
            map[name] = value;
        }
        if (!string.Equals(old, GetAttribute(name), StringComparison.Ordinal)) AttributeChanged(name, old);
    }

    /// <summary>读取 <see cref="SetAttributeOverride"/> 设置的值；没有时返回 null。</summary>
    public string? GetAttributeOverride(string name) => name is null ? null : _rare?.AttributeOverrides?[name];

    const int MaxOverrides = 256;
    const int MaxOverrideValueLength = 4096;
    static readonly char[] s_forbiddenStyleChars = { ';', '{', '}' };
    static readonly char[] s_structuralStyleChars = { '"', '\'', '(', ')', '[', ']', '\\', '/' };

    /// <summary>
    /// 值是否自成一体：引号与括号配对、没有注释开头、没有悬空的转义。否则它会吞掉拼接在其后的声明
    /// （未闭合的字符串、<c>(</c> 块或注释一直延续到文本末尾），使其他覆盖失效。
    /// 优先使用栈上 <c>stackalloc char[32]</c>（<c>translate3d(...)</c> 等 60Hz 热路径零堆分配）。
    /// </summary>
    static bool IsSelfContainedValue(string v)
    {
        if (v.IndexOfAny(s_structuralStyleChars) < 0) return true;
        Span<char> stack = stackalloc char[32];
        int depth = 0;
        Stack<char>? overflow = null;
        char quote = '\0';
        for (int i = 0; i < v.Length; i++)
        {
            char c = v[i];
            if (quote != '\0')
            {
                if (c == '\\') i++;
                else if (c == quote) quote = '\0';
                else if (c is '\n' or '\r' or '\f') return false;
                continue;
            }
            switch (c)
            {
                case '\\':
                    if (++i >= v.Length) return false;
                    break;
                case '"' or '\'':
                    quote = c;
                    break;
                case '(':
                    if (depth < stack.Length) stack[depth++] = ')';
                    else (overflow ??= new Stack<char>()).Push(')');
                    break;
                case '[':
                    if (depth < stack.Length) stack[depth++] = ']';
                    else (overflow ??= new Stack<char>()).Push(']');
                    break;
                case ')' or ']':
                    if (overflow is { Count: > 0 })
                    {
                        if (overflow.Pop() != c) return false;
                    }
                    else
                    {
                        if (depth == 0 || stack[--depth] != c) return false;
                    }
                    break;
                case '/':
                    if (i + 1 < v.Length && v[i + 1] == '*') return false;
                    break;
            }
        }
        return quote == '\0' && depth == 0 && (overflow is null || overflow.Count == 0);
    }

    static void ValidateOverrideName(string name, string paramName)
    {
        if (name is null) throw new ArgumentNullException(paramName);
        if (name.Length == 0 || name.Length > 256) throw new ArgumentException("名称为空或过长。", paramName);
        foreach (char c in name)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
            if (!ok) throw new ArgumentException("名称只能包含字母、数字、- 与 _：" + name, paramName);
        }
    }

    [ThreadStatic] static StringBuilder? t_composeStyleBuilder;

    string ComposeStyle()
    {
        var sb = t_composeStyleBuilder;
        if (sb is null)
        {
            sb = new StringBuilder(128);
            t_composeStyleBuilder = sb;
        }
        else
        {
            sb.Clear();
        }
        var r = _rare!;
        var node = r.InlineStyle;
        if (!string.IsNullOrWhiteSpace(node))
        {
            sb.Append(node!.TrimEnd());
            if (sb[sb.Length - 1] != ';') sb.Append(';');
        }
        foreach (var kv in r.StyleOverrides!)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(kv.Key).Append(": ").Append(kv.Value).Append(';');
        }
        string result = sb.ToString();
        if (sb.Capacity > 4096) t_composeStyleBuilder = null;
        return result;
    }

    // ------------------------------------------------------------ 脏标记

    public ElementDirtyFlags DirtyFlags => _dirty;

    /// <summary>后代中存在的脏标记（用于只沿脏路径遍历）。</summary>
    public ElementDirtyFlags DescendantDirtyFlags => _descendantDirty;

    // 宽容器只登记少量脏分支。无索引或索引溢出时仍按原来的脏标记遍历全部子节点。
    internal List<Element>? DirtyBranches =>
        _children.Count >= 64 && _descendantDirty != ElementDirtyFlags.None && (_dirty & ElementDirtyFlags.Children) == 0
        && _rare?.DirtyBranches is { Count: > 0 } branches ? branches : null;

    void NoteDirtyChild(Element child)
    {
        if ((_dirty & ElementDirtyFlags.Children) != 0) return;
        var branches = _rare?.DirtyBranches;
        if (_descendantDirty == ElementDirtyFlags.None)
        {
            branches ??= Rare.DirtyBranches = new List<Element>(8);
            branches.Clear();
            EnsureIndices();
        }
        else if (branches is not { Count: > 0 }) return;

        // 匿名盒不一定在元素子表中。结构变化、过密或无法证明下标有效时放弃本轮索引。
        int index = child._index;
        if (!_indicesValid || (uint)index >= (uint)_children.Count || !ReferenceEquals(_children[index], child))
        {
            branches.Clear();
            return;
        }
        int pos = branches.Count;
        while (pos > 0 && branches[pos - 1]._index > index) pos--;
        if (pos > 0 && ReferenceEquals(branches[pos - 1], child)) return;
        if (branches.Count == 64) branches.Clear();
        else branches.Insert(pos, child);
    }

    /// <summary>
    /// 最近一次把本元素（或其后代）标脏的来源元素；没有记录时为 null。
    /// </summary>
    internal Element? InvalidatedBy => _rare?.InvalidatedBy;

    /// <summary>最近一次标脏来源上的属性名（<c>id</c>、<c>class</c>、<c>style</c>、自定义属性名等）；未知时为 null。</summary>
    internal string? InvalidatedByProperty => _rare?.InvalidatedByProperty;

    /// <summary>打脏标记并向祖先传播「后代脏」，同时请求一帧。</summary>
    public void MarkDirty(ElementDirtyFlags flags) => MarkDirty(flags, this, null);

    /// <summary>打脏标记并记录来源属性（本元素即来源，同时更新祖先的 <c>invalidatedBy</c>）。</summary>
    internal void MarkDirty(ElementDirtyFlags flags, string property) => MarkDirty(flags, this, property);

    void MarkDirty(ElementDirtyFlags flags, Element source, string? property)
    {
        if (flags == ElementDirtyFlags.None) return;
        if ((flags & ElementDirtyFlags.Style) != 0 && Render is { } rb)
        {
            if (ReferenceEquals(source, this) && string.Equals(property, "style", StringComparison.Ordinal))
            {
                if ((_dirty & ElementDirtyFlags.Style) == 0) rb.InlineStyleOnlyDirty = true;
            }
            else
            {
                rb.InlineStyleOnlyDirty = false;
                rb.BaseStyleNoInline = null;
            }
        }
        _dirty |= flags;
        if (_root is { TrackInvalidation: true })
        {
            var r = Rare;
            r.InvalidatedBy = source;
            r.InvalidatedByProperty = property;
            for (var child = this; child._parent is { } p; child = p)
            {
                if (p._children.Count >= 64) p.NoteDirtyChild(child);
                var pr = p.Rare;
                pr.InvalidatedBy = source;
                pr.InvalidatedByProperty = property;
                p._descendantDirty |= flags;
            }
        }
        else
        {
            PropagateDirty(flags);
        }
        _root?.OnElementDirty();
    }

    /// <summary>
    /// 帧管线内部标记（行内格式化上下文的匿名段落在布局阶段重建时）：打脏标记并向祖先传播「后代脏」，
    /// 但不改写失效来源（匿名盒不是 DevTools 可见的来源），也不请求新的一帧（调用方正处于帧内）。
    /// </summary>
    internal void MarkDirtyQuiet(ElementDirtyFlags flags)
    {
        if (flags == ElementDirtyFlags.None) return;
        if ((flags & ElementDirtyFlags.Style) != 0 && Render is { } rb)
        {
            rb.InlineStyleOnlyDirty = false;
            rb.BaseStyleNoInline = null;
        }
        _dirty |= flags;
        PropagateDirty(flags);
    }

    /// <summary>样式阶段内部标记：只登记本元素「有脏后代」，使随后的 <see cref="MarkDirtyQuiet"/> 止于本元素，不再弄脏已处理过的祖先。</summary>
    internal void NoteDescendantDirtyQuiet(ElementDirtyFlags flags) => _descendantDirty |= flags;

    void PropagateDirty(ElementDirtyFlags flags)
    {
        for (var child = this; child._parent is { } p; child = p)
        {
            // 即使父节点已经有相同的位，新变脏的兄弟也必须先登记再停止向上冒泡。
            if (p._children.Count >= 64) p.NoteDirtyChild(child);
            if ((p._descendantDirty & flags) == flags) break;
            p._descendantDirty |= flags;
        }
    }

    /// <summary>帧管线处理完某一阶段后清除标记（本元素与后代标记分别清除）。</summary>
    public void ClearDirty(ElementDirtyFlags flags, bool includeDescendantFlags = true)
    {
        _dirty &= ~flags;
        if (includeDescendantFlags) _descendantDirty &= ~flags;
        if (_rare is { InvalidatedBy: not null } r
            && (flags & (ElementDirtyFlags.Style | ElementDirtyFlags.Layout)) != 0
            && ((_dirty | _descendantDirty) & (ElementDirtyFlags.Style | ElementDirtyFlags.Layout)) == 0)
        {
            r.InvalidatedBy = null;
            r.InvalidatedByProperty = null;
        }
    }

    // ------------------------------------------------------------ 协调器写入（只在变化时打标记与通知）

    internal void SetId(string? id)
    {
        var old = Id;
        if (string.Equals(old, id, StringComparison.Ordinal)) return;
        if (_data.Value is null || (_data.Value is string && (_elemFlags & ElemFlagInlineStyle) == 0))
        {
            if (id is null) _data = default;
            else _data = id;
        }
        else Rare.Id = id;
        MarkDirty(ElementDirtyFlags.Style, "id");
        _root?.NotifyIdChanged(this, old);
    }

    internal void SetClasses(ClassValue value)
    {
        string text = value.Text;
        if (string.Equals(_classText, text, StringComparison.Ordinal)) return;
        _classText = text;
        if (text.Length == 0)
        {
            _classes = Array.Empty<string>();
        }
        else if (TryGetCachedClasses(text, out var cached))
        {
            _classes = cached;
        }
        else
        {
            var split = value.Split();
            StoreCachedClasses(text, split);
            _classes = split;
        }
        MarkDirty(ElementDirtyFlags.Style, "class");
        _root?.NotifyClassesChanged(this);
    }

    static bool TryGetCachedClasses(string text, out string[] classes)
    {
        var cur = t_classSplitCache;
        if (cur is not null && cur.TryGetValue(text, out classes!)) return true;
        var prev = t_classSplitCachePrev;
        if (prev is not null && prev.TryGetValue(text, out classes!))
        {
            cur ??= t_classSplitCache = new Dictionary<string, string[]>(64, StringComparer.Ordinal);
            if (cur.Count < ClassSplitGenCapacity) cur[text] = classes;
            return true;
        }
        classes = null!;
        return false;
    }

    static void StoreCachedClasses(string text, string[] split)
    {
        var cur = t_classSplitCache ??= new Dictionary<string, string[]>(64, StringComparer.Ordinal);
        if (cur.Count >= ClassSplitGenCapacity)
        {
            var prev = t_classSplitCachePrev;
            if (prev is null)
            {
                t_classSplitCachePrev = cur;
                cur = t_classSplitCache = new Dictionary<string, string[]>(64, StringComparer.Ordinal);
            }
            else
            {
                prev.Clear();
                t_classSplitCachePrev = cur;
                cur = t_classSplitCache = prev;
            }
        }
        cur[text] = split;
    }

    internal void SetInlineStyle(string? text)
    {
        var prev = BaseInlineStyle;
        if (string.Equals(prev, text, StringComparison.Ordinal)) return;
        if (prev is not null && text is not null)
            _elemFlags |= ElemFlagDynamicInlineStyle;
        if (_data.Value is null || (_elemFlags & ElemFlagInlineStyle) != 0)
        {
            if (text is null)
            {
                _data = default;
                _elemFlags &= unchecked((byte)~ElemFlagInlineStyle);
            }
            else
            {
                _data = text;
                _elemFlags |= ElemFlagInlineStyle;
            }
        }
        else
        {
            var r = Rare;
            r.InlineStyle = text;
            if (r.StyleOverrides is not null) r.EffectiveStyle = ComposeStyle();
        }
        MarkDirty(ElementDirtyFlags.Style, "style");
        _root?.NotifyInlineStyleChanged(this);
    }

    internal void SetScope(string? scope)
    {
        if (string.Equals(_rare?.Scope, scope, StringComparison.Ordinal)) return;
        var r = Rare;
        r.Scope = scope;
        r.ScopeBit = scope is not null ? AwAUI.Css.Selectors.StyleElement.AttributeNameBit(scope) : 0;
        MarkDirty(ElementDirtyFlags.Style, "scope");
    }

    internal void SetRole(Role role)
    {
        if (Role == role) return;
        Rare.Role = role;
        PropertyChanged("role", ElementDirtyFlags.Style | ElementDirtyFlags.Semantics);
    }

    internal void SetAriaLabel(string? label)
    {
        if (string.Equals(_rare?.AriaLabel, label, StringComparison.Ordinal)) return;
        Rare.AriaLabel = label;
        PropertyChanged("aria-label", ElementDirtyFlags.Style | ElementDirtyFlags.Semantics);
    }

    internal void SetTabIndex(int? tabIndex)
    {
        int? old = _rare?.TabIndex;
        if (old == tabIndex) return;
        Rare.TabIndex = tabIndex;
        if (_root is { } root)
        {
            bool wasPos = old > 0;
            bool isPos = tabIndex > 0;
            if (wasPos != isPos) root.PositiveTabIndexCount += isPos ? 1 : -1;
        }
        PropertyChanged("tabindex", ElementDirtyFlags.Style | ElementDirtyFlags.Semantics);
    }

    /// <summary>反射为属性的字段变化：打标记并通知观察者。</summary>
    private protected void PropertyChanged(string name, ElementDirtyFlags flags)
    {
        MarkDirty(flags, name);
        _root?.NotifyPropertyChanged(this, name);
    }

    /// <summary>整体替换自定义属性（复制一份，描述对象之后被修改也不影响元素），逐项报告变化。O(属性数)。</summary>
    internal void SetAttributes(AttributeMap? map)
    {
        var old = _rare?.Attributes;
        if (AttributeMap.ContentEquals(old, map)) return;
        Rare.Attributes = map is null || map.Count == 0 ? null : new AttributeMap(map);
        if (old is not null)
        {
            foreach (var kv in old)
                if (map is null || !map.Contains(kv.Key)) AttributeChanged(kv.Key, kv.Value);
        }
        if (map is not null)
        {
            foreach (var kv in map)
            {
                var prev = old?[kv.Key];
                if (!string.Equals(prev, kv.Value, StringComparison.Ordinal)) AttributeChanged(kv.Key, prev);
            }
        }
    }

    void AttributeChanged(string name, string? oldValue)
    {
        if (_rare is not null && string.Equals(name, "part", StringComparison.OrdinalIgnoreCase)) _rare.Parts = null;
        MarkDirty(ElementDirtyFlags.Style, name);
        _root?.NotifyAttributeChanged(this, name, oldValue);
    }

    internal void SetHandlers(in HandlerStore handlers)
    {
        if (!handlers.HasValue)
        {
            if (_rare is not null) _rare.Handlers = default;
            return;
        }
        // ElementNode 在 Build() 返回后不可变，Element 也从不修改其 HandlerStore，直接按值拷贝 16B 结构体即可（零分配零数组复制）
        Rare.Handlers = handlers;
    }

    internal Delegate? GetHandler(EventKind kind) =>
        _rare is { } rare ? rare.Handlers.Get(kind) : null;

    // ------------------------------------------------------------ 子节点（协调器的宿主同步）

    /// <summary>用新的子节点顺序替换（由协调器在算出最少移动后调用）。</summary>
    internal void ReplaceChildren(List<Element> children)
    {
        _children = children;
        InvalidateIndices();
    }

    internal List<Element> MutableChildren => _children;

    internal void InvalidateIndices()
    {
        _indicesValid = false;
        _rare?.DirtyBranches?.Clear();
    }

    /// <summary>元素挂接到根或从根摘离时由 <see cref="SetRootRecursive"/> 调用。</summary>
    internal virtual void OnRootChanged(UIRoot? oldRoot, UIRoot? newRoot) { }

    ElementBindingObserver? Bindings
    {
        get => _data.Value as ElementBindingObserver ?? _rare?.Bindings;
        set
        {
            if (_data.Value is null or ElementBindingObserver)
            {
                if (value is null) _data = default;
                else _data = value;
            }
            else Rare.Bindings = value;
        }
    }

    /// <summary>配置或移除细粒度响应式直绑（类名、内联样式或文本内容）。</summary>
    internal void SetBinding(ElementBindingTarget target, Func<string?>? getter)
    {
        var head = Bindings;
        if (getter is null)
        {
            ElementBindingObserver? prev = null;
            for (var cur = head; cur is not null; cur = cur._next)
            {
                if (cur.Target == target)
                {
                    if (prev is null) Bindings = cur._next;
                    else prev._next = cur._next;
                    cur._next = null;
                    cur.Dispose();
                    return;
                }
                prev = cur;
            }
            return;
        }

        for (var cur = head; cur is not null; cur = cur._next)
        {
            if (cur.Target == target)
            {
                cur.UpdateGetter(getter);
                return;
            }
        }

        var obs = new ElementBindingObserver(this, target, getter) { _next = head };
        Bindings = obs;
        obs.EvaluateAndApply();
    }

    /// <summary>本元素是否挂接了文本内容直绑（<see cref="Text.BindContent"/> / <see cref="Text.BindFormatted{T}"/>）。</summary>
    internal bool HasTextBinding
    {
        get
        {
            for (var cur = Bindings; cur is not null; cur = cur._next)
                if (cur.Target == ElementBindingTarget.TextContent) return true;
            return false;
        }
    }

    /// <summary>配置或移除零字符串分配的格式化文本直绑（<see cref="Text.BindFormatted{T}"/>）。</summary>
    internal void SetFormattedTextBinding(Action<TextElement>? writer)
    {
        if (writer is null)
        {
            SetBinding(ElementBindingTarget.TextContent, null);
            return;
        }
        var head = Bindings;
        for (var cur = head; cur is not null; cur = cur._next)
        {
            if (cur.Target == ElementBindingTarget.TextContent)
            {
                cur.UpdateFormattedWriter(writer);
                return;
            }
        }
        var obs = new ElementBindingObserver(this, writer) { _next = head };
        Bindings = obs;
        obs.EvaluateAndApply();
    }

    void NotifyBindingsRootChanged(UIRoot? newRoot)
    {
        for (var cur = Bindings; cur is not null; cur = cur._next)
        {
            if (newRoot is not null) cur.OnAttached(newRoot);
            else cur.OnDetached();
        }
        if (_rare?.VisualBinding is { } vb)
        {
            if (newRoot is not null) vb.OnAttached(newRoot);
            else vb.OnDetached();
        }
    }

    /// <summary>把子树挂到 / 摘离根（叶子零分配直写，子树显式栈）。</summary>
    internal static void SetRootRecursive(Element top, UIRoot? root)
    {
        var topOld = top._root;
        if (ReferenceEquals(topOld, root)) return;
        if (top._children.Count == 0)
        {
            top._root = root;
            if (top._rare is { } tr)
            {
                if (tr.TabIndex > 0)
                {
                    if (topOld is not null) topOld.PositiveTabIndexCount--;
                    if (root is not null) root.PositiveTabIndexCount++;
                }
                if (tr.Bindings is not null || tr.VisualBinding is not null) top.NotifyBindingsRootChanged(root);
            }
            else if (top._data.Value is ElementBindingObserver) top.NotifyBindingsRootChanged(root);
            top.OnRootChanged(topOld, root);
            return;
        }
        var stack = t_rootWalkStack;
        t_rootWalkStack = null;
        stack ??= new Stack<Element>(16);
        try
        {
            stack.Push(top);
            while (stack.Count > 0)
            {
                var e = stack.Pop();
                var oldRoot = e._root;
                if (ReferenceEquals(oldRoot, root)) continue;
                e._root = root;
                if (e._rare is { } er)
                {
                    if (er.TabIndex > 0)
                    {
                        if (oldRoot is not null) oldRoot.PositiveTabIndexCount--;
                        if (root is not null) root.PositiveTabIndexCount++;
                    }
                    if (er.Bindings is not null || er.VisualBinding is not null) e.NotifyBindingsRootChanged(root);
                }
                else if (e._data.Value is ElementBindingObserver) e.NotifyBindingsRootChanged(root);
                e.OnRootChanged(oldRoot, root);
                var ch = e._children;
                for (int i = 0; i < ch.Count; i++)
                    if (!ReferenceEquals(ch[i]._root, root)) stack.Push(ch[i]);
            }
        }
        finally
        {
            stack.Clear();
            if (t_rootWalkStack is null && stack.Count == 0) t_rootWalkStack = stack;
        }
    }

    /// <summary>
    /// 不经协调器插入子元素（覆盖层的层元素）：<paramref name="index"/> 为 -1 时追加。挂在根上时设置根并通知观察者。
    /// 只用于没有任何实例记录（Fiber）管理其子节点的宿主（覆盖层根），或宿主同步会保留它的位置（根元素上的覆盖层根）。
    /// </summary>
    internal void InsertChildDirect(Element child, int index = -1)
    {
        if (child._parent is not null) throw new InvalidOperationException("元素 " + child + " 已有父节点。");
        if (ReferenceEquals(_children, s_noChildren)) _children = new List<Element>();
        if (index < 0 || index > _children.Count) index = _children.Count;
        _children.Insert(index, child);
        child._parent = this;
        InvalidateIndices();
        if (_root is not null) SetRootRecursive(child, _root);
        child.MarkInsertedDirty();
        _root?.NotifyChildInserted(this, child);
        MarkDirty(ElementDirtyFlags.Style | ElementDirtyFlags.Layout | ElementDirtyFlags.Children);
    }

    /// <summary>不经协调器移除子元素（与 <see cref="InsertChildDirect"/> 配对）。</summary>
    internal bool RemoveChildDirect(Element child)
    {
        if (!ReferenceEquals(child._parent, this)) return false;
        int index = _children.IndexOf(child);
        if (index < 0) return false;
        _children.RemoveAt(index);
        child._parent = null;
        InvalidateIndices();
        var root = _root;
        if (root is not null) root.OnSubtreeRemoved(this, child);
        SetRootRecursive(child, null);
        root?.NotifyChildRemoved(this, child);
        MarkDirty(ElementDirtyFlags.Style | ElementDirtyFlags.Layout | ElementDirtyFlags.Children);
        return true;
    }

    /// <summary>新插入的子树需要完整的样式、布局与绘制。</summary>
    internal void MarkInsertedDirty()
    {
        _rare?.DirtyBranches?.Clear();
        _dirty = ElementDirtyFlags.All;
        _descendantDirty = _children.Count > 0 ? ElementDirtyFlags.All : ElementDirtyFlags.None;
        MarkDirty(ElementDirtyFlags.All);
    }

    /// <summary>批量插入子节点时的本地标脏：仅设置自身与后代脏位，由宿主在循环外单次向上传播，避免宽容器 DirtyBranches 抖动。</summary>
    internal void MarkInsertedDirtyLocal()
    {
        if (_root is { TrackInvalidation: true })
        {
            MarkInsertedDirty();
            return;
        }
        _rare?.DirtyBranches?.Clear();
        _dirty = ElementDirtyFlags.All;
        _descendantDirty = _children.Count > 0 ? ElementDirtyFlags.All : ElementDirtyFlags.None;
    }

    /// <summary>配合 <see cref="MarkInsertedDirtyLocal"/> 在批量插入完成后单次通知祖先链与根。</summary>
    internal void NoteInsertedChildrenDirty()
    {
        _rare?.DirtyBranches?.Clear();
        _descendantDirty |= ElementDirtyFlags.All;
        PropagateDirty(ElementDirtyFlags.All);
        _root?.OnElementDirty();
    }

    public override string ToString()
    {
        var sb = new StringBuilder(_tag);
        if (Id is { } id) sb.Append('#').Append(id);
        foreach (var c in _classes) sb.Append('.').Append(c);
        return sb.ToString();
    }
}

/// <summary><see cref="Element.CompareDocumentPosition"/> 的结果（位与 DOM 的 <c>Node.DOCUMENT_POSITION_*</c> 相同）。</summary>
[Flags]
public enum DocumentPosition
{
    /// <summary>同一元素。</summary>
    None = 0,

    /// <summary>不在同一棵树中。</summary>
    Disconnected = 1,

    /// <summary>另一元素在本元素之前（树序）。</summary>
    Preceding = 2,

    /// <summary>另一元素在本元素之后。</summary>
    Following = 4,

    /// <summary>另一元素是本元素的祖先。</summary>
    Contains = 8,

    /// <summary>另一元素是本元素的后代。</summary>
    ContainedBy = 16,
}

/// <summary>纯文本节点（由 <see cref="NodeList"/> 中的字符串产生）。不参与 CSS 兄弟关系。</summary>
public sealed class TextNodeElement : Element
{
    string _text;

    public TextNodeElement(string text) : base("#text") => _text = text ?? "";

    public string Text => _text;

    internal void SetText(string text)
    {
        if (string.Equals(_text, text, StringComparison.Ordinal)) return;
        _text = text;
        MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        Root?.NotifyTextChanged(this);
    }

    public override string ToString() => "\"" + _text + "\"";
}

/// <summary><c>text</c> 元素：段落容器，行内排版在其内部进行。</summary>
public sealed class TextElement : Element
{
    string? _content;
    char[]? _formattedChars;
    int _formattedLength;
    bool _hasFormattedChars;
    IReadOnlyList<TextHighlightSpan>? _highlightSpans;

    public TextElement() : base("text") { }

    /// <summary>只读文本持久高亮区间（底色与可选文字色），由 <see cref="Text.HighlightSpans"/> 或 <see cref="TextBlock.HighlightSpans"/> 下发。</summary>
    public IReadOnlyList<TextHighlightSpan>? HighlightSpans => _highlightSpans;

    internal void SetHighlightSpans(IReadOnlyList<TextHighlightSpan>? spans)
    {
        if (TextSelection.HighlightSpansEqual(_highlightSpans, spans)) return;
        _highlightSpans = spans is { Count: > 0 } ? spans : null;
        MarkDirty(ElementDirtyFlags.Overlay);
    }

    /// <summary>段首的纯文本内容（若经零分配格式化写入，则在首次读取时惰性物化为 <see cref="string"/>）。</summary>
    public string? Content => _hasFormattedChars
        ? (_content ??= (_formattedLength == 0 ? "" : new string(_formattedChars!, 0, _formattedLength)))
        : _content;

    /// <summary>段首文本的只读字符跨度（高频格式化直绑读取时零字符串分配）。</summary>
    internal ReadOnlySpan<char> ContentSpan => _hasFormattedChars
        ? _formattedChars.AsSpan(0, _formattedLength)
        : (_content is not null ? _content.AsSpan() : ReadOnlySpan<char>.Empty);

    public override bool IsEmpty => (_hasFormattedChars ? _formattedLength == 0 : string.IsNullOrEmpty(_content)) && base.IsEmpty;

    internal void SetContent(string? content)
    {
        if (!_hasFormattedChars && string.Equals(_content, content, StringComparison.Ordinal)) return;
        if (_hasFormattedChars && content is not null && content.AsSpan().SequenceEqual(_formattedChars.AsSpan(0, _formattedLength)))
        {
            _content = content;
            _hasFormattedChars = false;
            return;
        }
        _hasFormattedChars = false;
        _formattedLength = 0;
        _content = content;
        NotifyContentChanged();
    }

    /// <summary>零字符串分配地写入格式化后的文本字符跨度（design/39 D87）。</summary>
    internal void SetFormattedContent(ReadOnlySpan<char> chars)
    {
        if (_hasFormattedChars && chars.SequenceEqual(_formattedChars.AsSpan(0, _formattedLength)))
            return;
        if (!_hasFormattedChars && _content is not null && chars.SequenceEqual(_content.AsSpan()))
            return;
        if (_formattedChars is null || _formattedChars.Length < chars.Length)
            _formattedChars = new char[Math.Max(chars.Length, 32)];
        chars.CopyTo(_formattedChars);
        _formattedLength = chars.Length;
        _hasFormattedChars = true;
        _content = null;
        NotifyContentChanged();
    }

    void NotifyContentChanged()
    {
        var box = Render;
        var root = Root;
        bool live = box is { HasLiveTextSlot: true } && ChildCount == 0 && root is not null;
        var flags = live ? ElementDirtyFlags.LiveText : ElementDirtyFlags.Layout | ElementDirtyFlags.Paint;
        // 帧内批量绑定无需逐项请求下一帧。保留脏位冒泡、宽父节点的脏子项索引和文本通知。
        if (root is { IsInFrame: true, TrackInvalidation: false })
        {
            MarkDirtyQuiet(flags);
            if (live) root.EnqueueLiveText(this, box!);
            root.NotifyTextChanged(this);
        }
        else if (live)
        {
            // 帧外 MarkDirty 可能同步运行宿主代码，入队前仍需复核挂载和渲染盒。
            MarkDirty(flags);
            root!.ScheduleLiveText(this);
            root.NotifyTextChanged(this);
        }
        else
        {
            MarkDirty(flags);
            Root?.NotifyTextChanged(this);
        }
    }
}

/// <summary><c>button</c> 元素：默认可聚焦，回车/空格激活。</summary>
public sealed class ButtonElement : Element
{
    public ButtonElement() : base("button") { }

    public override bool IsFocusableByDefault => true;

    public override bool CanBeDisabled => true;

    // 反射的属性名要与 Element.AttributeNameFilter 保持一致（那里按类型给出精确的属性名指纹）
    protected override string? GetReflectedAttribute(string name) => name switch
    {
        "disabled" => IsDisabled ? "" : null,
        _ => base.GetReflectedAttribute(name),
    };

    internal void SetDisabled(bool disabled)
    {
        if (IsDisabled == disabled) return;
        SetState(PseudoStates.Disabled, disabled);
        PropertyChanged("disabled", ElementDirtyFlags.Semantics);
        if (disabled) Root?.FocusManager.OnElementBecameUnfocusable(this);
    }
}

static class RoleNames
{
    public static string Get(Role role) => role switch
    {
        Role.Generic => "generic",
        Role.Button => "button",
        Role.Link => "link",
        Role.Text => "text",
        Role.Image => "img",
        Role.TextBox => "textbox",
        Role.CheckBox => "checkbox",
        Role.Radio => "radio",
        Role.Switch => "switch",
        Role.Slider => "slider",
        Role.ProgressBar => "progressbar",
        Role.ComboBox => "combobox",
        Role.ListBox => "listbox",
        Role.Option => "option",
        Role.List => "list",
        Role.ListItem => "listitem",
        Role.Tree => "tree",
        Role.TreeItem => "treeitem",
        Role.Grid => "grid",
        Role.Row => "row",
        Role.Cell => "gridcell",
        Role.Tab => "tab",
        Role.TabList => "tablist",
        Role.TabPanel => "tabpanel",
        Role.Menu => "menu",
        Role.MenuBar => "menubar",
        Role.MenuItem => "menuitem",
        Role.Dialog => "dialog",
        Role.AlertDialog => "alertdialog",
        Role.Alert => "alert",
        Role.Status => "status",
        Role.Tooltip => "tooltip",
        Role.Toolbar => "toolbar",
        Role.Separator => "separator",
        Role.Group => "group",
        Role.Region => "region",
        Role.Navigation => "navigation",
        Role.Heading => "heading",
        Role.Presentation => "presentation",
        _ => "",
    };
}
