using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using AwAUI.Css.Values;
using AwAUI.Platform;

namespace AwAUI.UI.Accessibility;

public sealed partial class AccessibilityTree
{
    static readonly HashSet<string> s_nameFromContents =
    [
        with(StringComparer.Ordinal),
        "button", "link", "checkbox", "radio", "switch", "tab", "menuitem", "menuitemcheckbox",
        "menuitemradio", "option", "heading", "tooltip", "text", "statictext", "paragraph",
        "cell", "gridcell", "columnheader", "rowheader", "row",
    ];

    /// <summary>
    /// WAI-ARIA 1.2 <c>childrenPresentational: true</c> 角色：其非交互后代（如按钮/单选框内的 Text、Icon、Image）
    /// 仅作为表现内容参与父节点名称计算，不再单独暴露为无障碍子节点，避免屏幕阅读器重复朗读（#292）。
    /// </summary>
    static readonly HashSet<string> s_presentationalChildren =
    [
        with(StringComparer.Ordinal),
        "button", "checkbox", "radio", "switch", "tab", "menuitem", "menuitemcheckbox",
        "menuitemradio", "option", "progressbar", "scrollbar", "separator", "slider", "img",
    ];

    static readonly char[] s_whitespace = { ' ', '\t', '\n', '\r', '\f' };

    readonly Dictionary<string, Element> _labelsByFor = new(StringComparer.Ordinal);
    readonly HashSet<string> _usedAccessKeys = new(StringComparer.OrdinalIgnoreCase);

    void RefreshScrolledNodes()
    {
        _clipCache.Clear();
        _version++;
        // 纯滚动不改变语义内容。按父先子后的顺序复制节点，保留旧节点的边界与父子关系。
        for (int i = 0; i < _nodes.Count; i++)
        {
            var previous = _nodes[i];
            var node = previous.CopyWithoutLinks();
            if (previous.Parent is { } parent) _byId[parent.Id].AddChild(node);
            else _rootNode = node;
            node.Bounds = node.Element.GetBoundingClientRect();
            ComputeVisibility(node.Element, node.Bounds, out var offscreen, out var visible);
            node.IsOffscreen = offscreen;
            node.VisibleBounds = visible;
            node.Actions = ComputeActions(node.Element, node.Role, node.State, offscreen);
            _nodes[i] = node;
            _byId[node.Id] = node;
        }
    }

    void Rebuild()
    {
        _clipCache.Clear();
        _buildCount++;
        _nodes.Clear();
        _byId.Clear();
        _elementsById.Clear();
        _labelsByFor.Clear();
        _usedAccessKeys.Clear();
        _skippedByStyle.Clear();
        _rootNode = null;

        var rootElement = _root.RootElement;
        CollectElementIds(rootElement);
        Visit(rootElement, null, forceRoot: true, inPresentationalChildren: false, transformed: false);
        if (_rootNode is null)
        {
            // 根被完全过滤时仍然暴露一个空的根节点，便于平台桥挂接。
            var fallback = CreateNode(rootElement, explicitRoleName: null, forceRoot: true, rootElement.AttributeNameFilter, transformed: true);
            _nodes.Add(fallback);
            _byId[fallback.Id] = fallback;
            _rootNode = fallback;
        }
        ResolveActiveDescendantFocus();
        _selectionVersion = _root.Selection.SelectionVersion;
        _layoutRevision = LayoutRevision;
        _hoverChanged = false;
        _checkBoundsOnRead = false;
        _dirty = false;
        PublishDiffEvents();
    }

    readonly Stack<Element> _idStack = new();
    /// <summary>
    /// W3C Core-AAM 1.2 §5.8.2：当获得焦点的复合容器通过 <c>aria-activedescendant</c> 指向某个已挂载且可见、启用的后代节点时，
    /// 将语义树中的 <see cref="AccessibilityState.Focused"/> 转移到该活动后代，使 UIA / AT-SPI2 / NSAccessibility 等平台桥
    /// 与 <see cref="FocusChangedAccessibilityEvent"/> 能够向屏幕阅读器报告当前活动项（#321）。
    /// </summary>
    void ResolveActiveDescendantFocus()
    {
        for (int i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            if ((node.State & AccessibilityState.Focused) == 0) continue;
            if (node.ActiveDescendant is not { Length: > 0 } activeId) return;
            if (!_byId.TryGetValue(activeId, out var target) || ReferenceEquals(target, node)) return;
            if ((target.State & (AccessibilityState.Hidden | AccessibilityState.Disabled)) != 0) return;
            if (!node.Element.IsInclusiveAncestorOf(target.Element)) return;
            node.State &= ~AccessibilityState.Focused;
            target.State |= AccessibilityState.Focused;
            return;
        }
    }

    void CollectElementIds(Element root)
    {
        var stack = _idStack;
        stack.Clear();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.Id is { Length: > 0 } id) _elementsById.TryAdd(id, e);
            if (string.Equals(e.Tag, "label", StringComparison.OrdinalIgnoreCase))
            {
                // 同时接受 HTML 的 for 与 JSX 风格的 htmlFor。
                var target = Trimmed(e.GetAttribute("for")) ?? Trimmed(e.GetAttribute("htmlfor"));
                if (target is not null)
                {
                    foreach (var targetId in SplitIds(target))
                        if (!_labelsByFor.ContainsKey(targetId)) _labelsByFor.Add(targetId, e);
                }
            }
            var children = e.Children;
            for (int i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
        }
    }

    AccessibilityNode? Visit(Element element, AccessibilityNode? parent, bool forceRoot, bool inPresentationalChildren, bool transformed)
    {
        ulong names = element.AttributeNameFilter;
        if (!forceRoot)
        {
            if (IsAriaHidden(element, names)) return null; // 整棵子树被剔除
            if (IsDisplayNone(element))
            {
                _skippedByStyle.Add(element);
                return null;
            }
        }

        // 遍历本来就从父到子。无变换时直接用布局边界，避免为每一个语义节点
        // 重走祖先链。变换、透视或视觉覆盖仍交由渲染管线按完整规则投影。
        transformed |= RenderPipeline.MayTransformBounds(element);
        var explicitRole = GetExplicitRole(element, names);
        bool presentation = !forceRoot && (explicitRole == "presentation" || explicitRole == "none");
        bool suppressedByPresentationalParent = !forceRoot && inPresentationalChildren
            && !IsInteractiveInPresentationalParent(element, explicitRole);
        bool semantic = forceRoot || (!presentation && !suppressedByPresentationalParent && IsSemantic(element, explicitRole));
        // visibility 可被后代改回 visible：只略过元素自身，继续遍历子树
        if (semantic && !forceRoot && IsVisibilityHidden(element))
        {
            _skippedByStyle.Add(element);
            semantic = false;
        }

        AccessibilityNode? node = null;
        if (semantic)
        {
            node = CreateNode(element, explicitRole, forceRoot, names, transformed);
            if (parent is null) _rootNode = node;
            else parent.AddChild(node);
            _nodes.Add(node);
            _byId.TryAdd(node.Id, node);
        }

        // 装饰性节点不产生语义节点，但它的子元素仍挂到最近的语义祖先下；文本不产生匿名节点。
        if (forceRoot && IsAriaHidden(element, names)) return node; // 根自身隐藏：保留（隐藏的）根，但不暴露其内容
        var effectiveParent = node ?? parent;
        bool childPresentational = inPresentationalChildren || (node is not null && s_presentationalChildren.Contains(node.Role));
        var children = element.Children;
        for (int i = 0; i < children.Count; i++)
        {
            var child = children[i];
            if (child.IsTextNode) continue;
            Visit(child, effectiveParent, forceRoot: false, inPresentationalChildren: childPresentational, transformed);
        }
        return node;
    }

    /// <summary>在 <c>childrenPresentational</c> 祖先内，仅保留真正可交互的子控件（例如 ListBox option 内的操作按钮）。</summary>
    static bool IsInteractiveInPresentationalParent(Element element, string? explicitRole)
    {
        if (element is TextElement || element is ImageElement || element is SvgElement) return false;
        if (element.IsFocusable || HasClickHandler(element)) return true;
        var role = explicitRole ?? InferRole(element);
        return role is "button" or "link" or "textbox" or "searchbox" or "checkbox" or "radio"
            or "switch" or "combobox" or "slider" or "spinbutton" or "tab"
            or "menuitem" or "menuitemcheckbox" or "menuitemradio";
    }

    AccessibilityNode CreateNode(Element element, string? explicitRoleName, bool forceRoot, ulong names, bool transformed)
    {
        var node = new AccessibilityNode(IdFor(element), element, this);

        string role;
        if (forceRoot && element.Parent is null && explicitRoleName is null) role = "root";
        else role = explicitRoleName ?? InferRole(element) ?? (HasExplicitName(element) ? ContainerRole(element) : "generic");
        node.Role = role;

        node.LabelledBy = SplitIds(Attr.AriaLabelledBy.Read(element, names));
        node.Controls = SplitIds(Attr.AriaControls.Read(element, names));
        node.DescribedBy = SplitIds(Attr.AriaDescribedBy.Read(element, names));
        node.LiveRegion = ComputeLiveRegion(element, role, names);
        node.IsStaticText = IsStaticTextRole(role);
        node.TextPattern = node.IsStaticText || role == "heading" ? ComputeTextPattern(element) : null;
        node.Name = ComputeName(node, names, out var mnemonic);
        node.Description = ComputeDescription(node, names);
        node.Value = ComputeValue(element, names);
        node.Bounds = transformed ? element.GetBoundingClientRect() : element.BoundingRect;
        ComputeVisibility(element, node.Bounds, out bool isOffscreen, out var visibleBounds);
        node.IsOffscreen = isOffscreen;
        node.VisibleBounds = visibleBounds;
        node.State = ComputeState(element, role, node.LiveRegion, names);
        node.Actions = ComputeActions(element, role, node.State, isOffscreen);
        node.HeadingLevel = ComputeHeadingLevel(element, role, names);
        node.PosInSet = ParseInt(Attr.AriaPosInSet.Read(element, names));
        node.SetSize = ParseInt(Attr.AriaSetSize.Read(element, names));
        node.Text = element is InputElement input ? new AccessibilityTextInfo(input) : null;

        ComputeAccessKey(element, mnemonic, node, names);
        node.ActiveDescendant = FirstId(Attr.AriaActiveDescendant.Read(element, names));
        node.HasPopup = ComputeHasPopup(element, names);
        node.Current = ComputeCurrent(element, names);
        node.Orientation = Token(Attr.AriaOrientation.Read(element, names));
        node.Level = ParseInt(Attr.AriaLevel.Read(element, names));
        node.ValueMin = ParseDouble(Attr.AriaValueMin.Read(element, names)) ?? ParseDouble(Attr.Min.Read(element, names));
        node.ValueMax = ParseDouble(Attr.AriaValueMax.Read(element, names)) ?? ParseDouble(Attr.Max.Read(element, names));
        node.ValueStep = ParseDouble(Attr.Step.Read(element, names));
        node.KeyShortcuts = Trimmed(Attr.AriaKeyShortcuts.Read(element, names));
        node.IsModal = Truthy(Attr.AriaModal.Read(element, names));
        node.Expanded = TriState(Attr.AriaExpanded.Read(element, names));
        node.Pressed = TriState(Attr.AriaPressed.Read(element, names));
        node.Selected = TriState(Attr.AriaSelected.Read(element, names));
        node.Checked = TriState(Attr.AriaChecked.Read(element, names));
        node.Busy = TriState(Attr.AriaBusy.Read(element, names));
        node.Invalid = ComputeInvalid(element, names);
        node.Atomic = Truthy(Attr.AriaAtomic.Read(element, names));
        node.Relevant = Trimmed(Attr.AriaRelevant.Read(element, names));
        return node;
    }

    // ------------------------------------------------------------ 过滤与角色

    static bool IsAriaHidden(Element element, ulong names)
    {
        var value = Attr.AriaHidden.Read(element, names);
        return value is not null && string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }

    static string? GetExplicitRole(Element element, ulong names)
    {
        var raw = Attr.Role.Read(element, names);
        if (raw is null) return null;
        var trimmed = raw.Trim();
        return trimmed.Length == 0 ? null : trimmed.ToLowerInvariant();
    }

    static bool IsSemantic(Element element, string? explicitRole)
    {
        if (explicitRole is not null) return true;
        if (InferRole(element) is not null) return true;
        if (element.IsFocusable) return true;
        if (HasClickHandler(element)) return true;
        if (HasExplicitName(element)) return true;
        if (IsUserScrollableContainer(element)) return true;
        return HasRelationshipOrStateAttributes(element);
    }

    static bool IsUserScrollableContainer(Element element)
    {
        int axes = RenderPipeline.ScrollAxes(element);
        bool userX = (axes & RenderPipeline.UserScrollX) != 0;
        bool userY = (axes & RenderPipeline.UserScrollY) != 0;
        if (!userX && !userY) return false;
        if (element._scroll is not { _hasMetrics: true } c) return false;
        return (userY && c.MaxOffsetY > 0.5) || (userX && c.MaxOffsetX > 0.5);
    }

    static bool HasClickHandler(Element element) => element.GetHandler(EventKind.Click) is not null;

    static bool HasExplicitName(Element element)
    {
        ulong names = element.AttributeNameFilter;
        if (Trimmed(Attr.AriaLabel.Read(element, names)) is not null) return true;
        if (Trimmed(Attr.AriaLabelledBy.Read(element, names)) is not null) return true;
        if (element is ImageElement image && !string.IsNullOrEmpty(image.Alt)) return true;
        if (Trimmed(Attr.Alt.Read(element, names)) is not null) return true;
        return Trimmed(Attr.Title.Read(element, names)) is not null;
    }

    // 在完整构建时，一个语义节点要查询数十个可选属性。沿用 CSS 选择器使用的
    // 属性名指纹，只有肯定不存在的名称才跳过查询。散列碰撞与自定义反射类型仍走 GetAttribute。
    readonly struct Attr(string name)
    {
        readonly ulong _bit = AwAUI.Css.Selectors.StyleElement.AttributeNameBit(name);
        [MethodImpl(MethodImplOptions.NoInlining)]
        public string? Read(Element element, ulong names) => (names & _bit) != 0 ? element.GetAttribute(name) : null;

        public static readonly Attr AccessKey = new("accesskey");
        public static readonly Attr Alt = new("alt");
        public static readonly Attr AriaActiveDescendant = new("aria-activedescendant");
        public static readonly Attr AriaAtomic = new("aria-atomic");
        public static readonly Attr AriaBusy = new("aria-busy");
        public static readonly Attr AriaChecked = new("aria-checked");
        public static readonly Attr AriaControls = new("aria-controls");
        public static readonly Attr AriaCurrent = new("aria-current");
        public static readonly Attr AriaDescribedBy = new("aria-describedby");
        public static readonly Attr AriaDescription = new("aria-description");
        public static readonly Attr AriaHidden = new("aria-hidden");
        public static readonly Attr Role = new("role");
        public static readonly Attr AriaDisabled = new("aria-disabled");
        public static readonly Attr AriaExpanded = new("aria-expanded");
        public static readonly Attr AriaHasPopup = new("aria-haspopup");
        public static readonly Attr AriaInvalid = new("aria-invalid");
        public static readonly Attr AriaKeyShortcuts = new("aria-keyshortcuts");
        public static readonly Attr AriaLabel = new("aria-label");
        public static readonly Attr AriaLabelledBy = new("aria-labelledby");
        public static readonly Attr AriaLevel = new("aria-level");
        public static readonly Attr AriaLive = new("aria-live");
        public static readonly Attr AriaModal = new("aria-modal");
        public static readonly Attr AriaMultiSelectable = new("aria-multiselectable");
        public static readonly Attr AriaOrientation = new("aria-orientation");
        public static readonly Attr AriaPosInSet = new("aria-posinset");
        public static readonly Attr AriaPressed = new("aria-pressed");
        public static readonly Attr AriaReadOnly = new("aria-readonly");
        public static readonly Attr AriaRelevant = new("aria-relevant");
        public static readonly Attr AriaRequired = new("aria-required");
        public static readonly Attr AriaSelected = new("aria-selected");
        public static readonly Attr AriaSetSize = new("aria-setsize");
        public static readonly Attr AriaValueMax = new("aria-valuemax");
        public static readonly Attr AriaValueMin = new("aria-valuemin");
        public static readonly Attr AriaValueNow = new("aria-valuenow");
        public static readonly Attr AriaValueText = new("aria-valuetext");
        public static readonly Attr Disabled = new("disabled");
        public static readonly Attr Hidden = new("hidden");
        public static readonly Attr Max = new("max");
        public static readonly Attr Min = new("min");
        public static readonly Attr ReadOnly = new("readonly");
        public static readonly Attr Required = new("required");
        public static readonly Attr Step = new("step");
        public static readonly Attr Title = new("title");
    }

    static readonly Attr[] s_relationshipAndState =
    [
        Attr.AriaExpanded, Attr.AriaPressed, Attr.AriaChecked, Attr.AriaSelected,
        Attr.AriaLive, Attr.AriaPosInSet, Attr.AriaSetSize, Attr.AriaValueNow,
        Attr.AriaValueText, Attr.AriaValueMin, Attr.AriaValueMax, Attr.AriaControls,
        Attr.AriaDescribedBy, Attr.AriaActiveDescendant, Attr.AriaHasPopup, Attr.AriaCurrent,
        Attr.AriaOrientation, Attr.AriaLevel, Attr.AriaModal, Attr.AriaKeyShortcuts,
        Attr.AriaBusy, Attr.AriaInvalid, Attr.AriaAtomic, Attr.AriaRelevant,
        Attr.AccessKey,
    ];

    static bool HasRelationshipOrStateAttributes(Element element)
    {
        ulong names = element.AttributeNameFilter;
        foreach (var attr in s_relationshipAndState)
            if (attr.Read(element, names) is not null) return true;
        return false;
    }

    static string? InferRole(Element element)
    {
        if (element is TextNodeElement) return null;

        // 段落与文本块是只读静态文本；仅供布局的 Div 等容器不会命中这里。
        if (element is TextElement) return "statictext";

        if (element is ButtonElement) return "button";
        if (element is InputElement input) return InputRole(input);
        if (element is ImageElement image)
        {
            // alt="" 是显式的装饰性图片；缺少 alt 仍按 img 报告，便于审计。
            if (string.Equals(image.Alt, "", StringComparison.Ordinal) && !HasExplicitName(image)) return null;
            return "img";
        }
        if (element is SvgElement)
            return HasExplicitName(element) ? "img" : null;

        switch (element.Tag.ToLowerInvariant())
        {
            case "a": return element.GetAttribute("href") is not null ? "link" : null;
            case "img": return "img";
            case "h1": case "h2": case "h3": case "h4": case "h5": case "h6": return "heading";
            case "ul": case "ol": return "list";
            case "li": return "listitem";
            case "table": return "table";
            case "thead": case "tbody": case "tfoot": return "rowgroup";
            case "tr": return "row";
            case "td": return "cell";
            case "th": return "columnheader";
            case "select": return "combobox";
            case "option": return "option";
            case "dialog": return "dialog";
            case "nav": return "navigation";
            case "main": return "main";
            case "article": return "article";
            case "aside": return "complementary";
            case "header": return "banner";
            case "footer": return "contentinfo";
            case "progress": return "progressbar";
            case "hr": return "separator";
            case "summary": return "button";
            case "menu": return "menu";
            case "textarea": return "textbox";
            case "section": return HasExplicitName(element) ? "region" : null;
            case "form": return HasExplicitName(element) ? "form" : null;
        }

        if (HasClickHandler(element)) return "button";
        if (HasExplicitName(element)) return ContainerRole(element);
        return null;
    }

    static string InputRole(InputElement input)
    {
        if (input.IsMultiline) return "textbox";
        var type = input.InputType?.ToLowerInvariant();
        switch (type)
        {
            case "checkbox": return "checkbox";
            case "radio": return "radio";
            case "range": return "slider";
            case "number": return "spinbutton";
            case "search": return "searchbox";
            default: return "textbox";
        }
    }

    static string ContainerRole(Element element)
    {
        switch (element.Tag.ToLowerInvariant())
        {
            case "section": return "region";
            case "form": return "form";
            case "article": return "article";
            case "nav": return "navigation";
            case "main": return "main";
            default: return "group";
        }
    }

    // ------------------------------------------------------------ 名称、描述、值

    /// <summary>
    /// 按 ARIA 的名称计算顺序得出可访问名称：
    /// <c>aria-labelledby</c> → 关联的 <c>label</c>（for 或包裹）→ <c>aria-label</c> → <c>alt</c> → 文本内容 → <c>title</c>。
    /// 内容中的 Windows 风格 <c>&amp;X</c> 助记符会被去掉，并通过 <paramref name="mnemonic"/> 返回访问键。
    /// </summary>
    string? ComputeName(AccessibilityNode node, ulong names, out char? mnemonic)
    {
        var element = node.Element;
        string role = node.Role;
        mnemonic = null;
        if (ReferenceNames(node.LabelledBy) is { } label) return label;

        // 2. 关联标签：for 指向本元素，或包裹本元素的 label。
        var labelElement = FindLabelElement(element);
        if (labelElement is not null)
        {
            var labelText = CollectVisibleText(labelElement);
            if (labelText.Length > 0) return StripMnemonic(labelText, out mnemonic);
        }

        // 3. aria-label。
        var ariaLabel = Trimmed(Attr.AriaLabel.Read(element, names));
        if (ariaLabel is not null) return ariaLabel;

        // 4. 图片替代文本。
        if (element is ImageElement image && !string.IsNullOrEmpty(image.Alt))
        {
            var alt = Trimmed(image.Alt);
            if (alt is not null) return alt;
        }

        var altAttribute = Trimmed(Attr.Alt.Read(element, names));
        if (altAttribute is not null) return altAttribute;

        // 5. 文本内容（按钮、链接、标题等，或无独立语义后代的容器）。
        if (s_nameFromContents.Contains(role) || (role != "root" && !HasSemanticDescendant(element)))
        {
            var text = node.TextPattern?.Value ?? CollectVisibleText(element);
            if (text.Length > 0) return StripMnemonic(text, out mnemonic);
        }

        // 6. title 回退。
        return Trimmed(Attr.Title.Read(element, names));
    }

    /// <summary>
    /// 找出与本元素关联的 <c>label</c>：先按 <c>for</c> 匹配，再沿祖先寻找包裹式 label。
    /// 标签自身、或没有文本的标签不会贡献名称。
    /// </summary>
    Element? FindLabelElement(Element element)
    {
        if (element.Id is { Length: > 0 } id && _labelsByFor.TryGetValue(id, out var byFor)) return byFor;
        for (var parent = element.Parent; parent is not null; parent = parent.Parent)
        {
            if (string.Equals(parent.Tag, "label", StringComparison.OrdinalIgnoreCase)) return parent;
        }
        return null;
    }

    /// <summary>
    /// 去掉 Windows 风格的 <c>&amp;X</c> 助记符标记并返回访问键字符。<c>&amp;&amp;</c> 表示字面量 <c>&amp;</c>。
    /// 只取第一个有效助记符作为访问键，后续标记仍会被去掉。
    /// </summary>
    static string StripMnemonic(string text, out char? key)
    {
        key = null;
        int amp = text.IndexOf('&');
        if (amp < 0) return text;

        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c != '&')
            {
                sb.Append(c);
                i++;
                continue;
            }
            if (i + 1 < text.Length && text[i + 1] == '&')
            {
                sb.Append('&');
                i += 2;
                continue;
            }
            if (i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && !key.HasValue)
            {
                char candidate = text[i + 1];
                key = char.ToUpperInvariant(candidate);
                sb.Append(candidate);
                i += 2;
                continue;
            }
            if (i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]))
            {
                sb.Append(text[i + 1]);
                i += 2;
                continue;
            }
            sb.Append('&');
            i++;
        }
        return sb.ToString();
    }

    /// <summary>
    /// 子树中是否有会单独成为语义节点的后代。没有时（纯文本/装饰性盒子）文本可以直接作为本节点的名称，
    /// 这样实时区域与只含文本的容器也向辅助技术暴露可读内容；列表、表格等有语义子项时则不会把全部文本当作名称。
    /// </summary>
    static bool HasSemanticDescendant(Element element)
    {
        var children = element.Children;
        if (children.Count == 0) return false;
        var stack = new Stack<Element>();
        for (int i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
        while (stack.Count > 0)
        {
            var child = stack.Pop();
            if (child.IsTextNode) continue;
            ulong names = child.AttributeNameFilter;
            if (IsAriaHidden(child, names)) continue;
            var role = GetExplicitRole(child, names);
            bool presentation = role == "presentation" || role == "none";
            if (!presentation && IsSemantic(child, role)) return true;
            var kids = child.Children;
            for (int i = kids.Count - 1; i >= 0; i--) stack.Push(kids[i]);
        }
        return false;
    }

    string? ReferenceNames(IReadOnlyList<string> ids, HashSet<Element>? visited = null)
    {
        if (ids.Count == 0) return null;
        visited ??= [];
        List<string> parts = [with(capacity: ids.Count)];
        foreach (var id in ids)
            if (_elementsById.TryGetValue(id, out var target) && ReferenceName(target, visited) is { } name)
                parts.Add(name);
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    string? ReferenceName(Element element, HashSet<Element> visited)
    {
        if (!visited.Add(element)) return null;

        var label = Trimmed(element.GetAttribute("aria-label"));
        if (label is not null) return label;

        if (ReferenceNames(SplitIds(element.GetAttribute("aria-labelledby")), visited) is { } name) return name;

        if (element is ImageElement image && !string.IsNullOrEmpty(image.Alt))
        {
            var alt = Trimmed(image.Alt);
            if (alt is not null) return alt;
        }

        var altAttribute = Trimmed(element.GetAttribute("alt"));
        if (altAttribute is not null) return altAttribute;

        var text = CollectVisibleText(element);
        if (text.Length > 0)
        {
            char? ignored;
            return StripMnemonic(text, out ignored);
        }

        return Trimmed(element.GetAttribute("title"));
    }

    string? ComputeDescription(AccessibilityNode node, ulong names)
    {
        var element = node.Element;
        var description = Trimmed(Attr.AriaDescription.Read(element, names)) ?? ReferenceNames(node.DescribedBy);
        if (description is not null) return description;
        var title = Trimmed(Attr.Title.Read(element, names));
        return string.Equals(title, node.Name, StringComparison.Ordinal) ? null : title;
    }

    static string? ComputeValue(Element element, ulong names)
    {
        if (element is InputElement passwordInput && passwordInput.IsPassword)
            return TextEditing.Mask(passwordInput.Value);
        return Trimmed(Attr.AriaValueText.Read(element, names)) ?? Trimmed(Attr.AriaValueNow.Read(element, names))
            ?? (element as InputElement)?.Value;
    }

    static bool IsStaticTextRole(string role) => role is
        "statictext" or "text" or "paragraph";

    AccessibilityTextPatternInfo? ComputeTextPattern(Element element)
    {
        if (element is not TextElement) return null;
        var value = CollectVisibleText(element);
        int start = 0, end = 0;
        if (_root.Selection.TryGetSelectionRange(element, out int rangeStart, out int rangeEnd))
        {
            start = rangeStart;
            end = rangeEnd;
        }
        return new AccessibilityTextPatternInfo(value, start, end);
    }

    /// <summary>
    /// 计算访问键：显式 <c>accesskey</c> 优先（约定为 Ctrl+Alt；原文为大写字母时再加 Shift），
    /// 否则使用名称中的 <c>&amp;X</c> 助记符（Alt）。同一语义树中重复的访问键只保留第一个节点。
    /// </summary>
    void ComputeAccessKey(Element element, char? mnemonic, AccessibilityNode node, ulong names)
    {
        char? key = mnemonic;
        var modifiers = AccessKeyModifiers.Alt;

        var explicitKey = FirstAccessKeyChar(Attr.AccessKey.Read(element, names));
        if (explicitKey.HasValue)
        {
            key = char.ToUpperInvariant(explicitKey.Value);
            modifiers = AccessKeyModifiers.Ctrl | AccessKeyModifiers.Alt;
            if (char.IsUpper(explicitKey.Value)) modifiers |= AccessKeyModifiers.Shift;
        }

        if (!key.HasValue) return;
        string text = char.ToUpperInvariant(key.Value).ToString();
        if (!_usedAccessKeys.Add(text)) return;
        node.AccessKey = text;
        node.AccessKeyModifiers = modifiers;
    }

    static char? FirstAccessKeyChar(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        foreach (char c in value!)
            if (!char.IsWhiteSpace(c)) return c;
        return null;
    }

    static string? FirstId(string? value)
    {
        var ids = SplitIds(value);
        return ids.Count == 0 ? null : ids[0];
    }

    static string? Token(string? value) => Trimmed(value)?.ToLowerInvariant();

    static string? ComputeHasPopup(Element element, ulong names)
    {
        var value = Token(Attr.AriaHasPopup.Read(element, names));
        if (value is null || value == "false") return null;
        if (value == "true") return "menu"; // ARIA 1.1 的 true 等价于 menu
        return value is "menu" or "listbox" or "tree" or "grid" or "dialog" ? value : null;
    }

    static string? ComputeCurrent(Element element, ulong names)
    {
        var value = Token(Attr.AriaCurrent.Read(element, names));
        if (value is null || value == "false") return null;
        return value == "true" || value is "page" or "step" or "location" or "date" or "time" ? value : null;
    }

    static string? ComputeInvalid(Element element, ulong names)
    {
        var value = Token(Attr.AriaInvalid.Read(element, names));
        if (value is null || value == "false") return null;
        return value;
    }

    /// <summary>三态属性：true / false；mixed 与缺失返回 null（mixed 由 <see cref="AccessibilityState.Mixed"/> 表达）。</summary>
    static bool? TriState(string? value)
    {
        if (value is null) return null;
        var trimmed = value.Trim();
        if (EqualsIgnoreCase(trimmed, "true")) return true;
        if (EqualsIgnoreCase(trimmed, "false")) return false;
        return null;
    }

    static double? ParseDouble(string? value)
    {
        if (value is null) return null;
        return double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double result) ? result : null;
    }

    // The common leaf case already owns its text. Do not allocate a stack and
    // two builders per node merely to append and then trim a trailing space.
    static string CollectVisibleText(Element root)
    {
        if (root.Children.Count == 0) return root is TextElement leaf ? Normalize(leaf.Content ?? "") : "";
        var sb = new StringBuilder();
        if (root is TextElement rootText && rootText.Content is { Length: > 0 } rootContent)
            sb.Append(rootContent).Append(' ');
        var stack = new Stack<Element>();
        var children = root.Children;
        for (int i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            ulong names = element.AttributeNameFilter;
            if (IsAriaHidden(element, names)) continue;
            if (element is TextNodeElement textNode)
            {
                sb.Append(textNode.Text).Append(' ');
                continue;
            }
            if (Trimmed(Attr.AriaLabel.Read(element, names)) is { } ariaLabel)
            {
                sb.Append(ariaLabel).Append(' ');
                continue;
            }
            if (element is ImageElement image && !string.IsNullOrEmpty(image.Alt))
            {
                sb.Append(image.Alt).Append(' ');
                continue;
            }
            if (Trimmed(Attr.Alt.Read(element, names)) is { } alt)
            {
                sb.Append(alt).Append(' ');
                continue;
            }
            if (element is TextElement textElement && textElement.Content is { Length: > 0 } content)
                sb.Append(content).Append(' ');
            var kids = element.Children;
            for (int i = kids.Count - 1; i >= 0; i--) stack.Push(kids[i]);
        }
        return Normalize(sb.ToString());
    }

    static string Normalize(string text)
    {
        int i = 0;
        while (i < text.Length && (!char.IsWhiteSpace(text[i]) ||
               (text[i] == ' ' && i > 0 && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1])))) i++;
        if (i == text.Length) return text;

        var sb = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space)
            {
                sb.Append(' ');
                space = false;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    static string? Trimmed(string? value)
    {
        if (value is null) return null;
        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    static IReadOnlyList<string> SplitIds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();
        return value!.Split(s_whitespace, StringSplitOptions.RemoveEmptyEntries);
    }

    // ------------------------------------------------------------ 状态与动作

    static AccessibilityState ComputeState(Element element, string role, AccessibilityLiveRegion live, ulong names)
    {
        var state = AccessibilityState.None;

        if (element.IsDisabled || Truthy(Attr.AriaDisabled.Read(element, names)) || Truthy(Attr.Disabled.Read(element, names)))
            state |= AccessibilityState.Disabled;

        var checkedValue = Attr.AriaChecked.Read(element, names);
        if (EqualsIgnoreCase(checkedValue, "mixed")) state |= AccessibilityState.Mixed;
        else if (EqualsIgnoreCase(checkedValue, "true")) state |= AccessibilityState.Checked;

        if (EqualsIgnoreCase(Attr.AriaSelected.Read(element, names), "true")) state |= AccessibilityState.Selected;
        if (EqualsIgnoreCase(Attr.AriaExpanded.Read(element, names), "true")) state |= AccessibilityState.Expanded;
        var pressed = Attr.AriaPressed.Read(element, names);
        if (EqualsIgnoreCase(pressed, "true") || EqualsIgnoreCase(pressed, "mixed"))
            state |= AccessibilityState.Pressed;

        var invalid = Attr.AriaInvalid.Read(element, names);
        if (EqualsIgnoreCase(invalid, "true") || EqualsIgnoreCase(invalid, "grammar") || EqualsIgnoreCase(invalid, "spelling"))
            state |= AccessibilityState.Invalid;

        if (EqualsIgnoreCase(Attr.AriaBusy.Read(element, names), "true")) state |= AccessibilityState.Busy;
        if (IsAriaHidden(element, names) || Attr.Hidden.Read(element, names) is not null) state |= AccessibilityState.Hidden;
        if (element.IsFocused) state |= AccessibilityState.Focused;
        if (Truthy(Attr.AriaRequired.Read(element, names)) || Truthy(Attr.Required.Read(element, names)))
            state |= AccessibilityState.Required;
        if ((element is InputElement input && input.ReadOnly) || Truthy(Attr.AriaReadOnly.Read(element, names))
            || Truthy(Attr.ReadOnly.Read(element, names)))
            state |= AccessibilityState.ReadOnly;
        if (element is InputElement pwd && pwd.IsPassword) state |= AccessibilityState.Password;
        if (Truthy(Attr.AriaMultiSelectable.Read(element, names))) state |= AccessibilityState.MultiSelectable;
        if (live != AccessibilityLiveRegion.Off) state |= AccessibilityState.LiveRegion;
        if (IsStaticTextRole(role) || role == "heading") state |= AccessibilityState.ReadOnly;
        return state;
    }

    static AccessibilityAction ComputeActions(Element element, string role, AccessibilityState state, bool isOffscreen)
    {
        // 不可达离屏（零尺寸、折叠裁切、滚动范围外）或隐藏节点不暴露任何交互动作。
        if (isOffscreen || (state & AccessibilityState.Hidden) != 0)
            return AccessibilityAction.None;

        var actions = AccessibilityAction.None;
        ulong names = element.AttributeNameFilter;
        bool disabled = (state & AccessibilityState.Disabled) != 0;

        if (HasClickHandler(element) || IsInvokableRole(role)) actions |= AccessibilityAction.Invoke;
        if (element.IsFocusable) actions |= AccessibilityAction.Focus;
        if (role is "checkbox" or "radio" or "switch" || Attr.AriaPressed.Read(element, names) is not null)
            actions |= AccessibilityAction.Toggle;
        if (element is InputElement input && !input.IsDisabled && !input.ReadOnly)
            actions |= AccessibilityAction.SetValue;
        if (!disabled && (role is "slider" or "spinbutton"))
            actions |= AccessibilityAction.Increment | AccessibilityAction.Decrement;
        if (HasScrollAncestor(element)) actions |= AccessibilityAction.ScrollIntoView;
        actions |= ComputeScrollPageActions(element);
        if (Attr.AriaExpanded.Read(element, names) is not null)
            actions |= AccessibilityAction.Expand | AccessibilityAction.Collapse;
        return actions;
    }

    static AccessibilityAction ComputeScrollPageActions(Element element)
    {
        int axes = RenderPipeline.ScrollAxes(element);
        bool userX = (axes & RenderPipeline.UserScrollX) != 0;
        bool userY = (axes & RenderPipeline.UserScrollY) != 0;
        if ((!userX && !userY) || element._scroll is not { _hasMetrics: true } c)
            return AccessibilityAction.None;

        const double eps = 0.5;
        var actions = AccessibilityAction.None;
        bool canForward = (userY && c.MaxOffsetY > eps && c.OffsetY < c.MaxOffsetY - eps)
            || (userX && c.MaxOffsetX > eps && c.OffsetX < c.MaxOffsetX - eps);
        bool canBackward = (userY && c.MaxOffsetY > eps && c.OffsetY > eps)
            || (userX && c.MaxOffsetX > eps && c.OffsetX > eps);
        if (canForward) actions |= AccessibilityAction.ScrollForward;
        if (canBackward) actions |= AccessibilityAction.ScrollBackward;
        return actions;
    }

    static bool IsInvokableRole(string role) => role is
        "button" or "link" or "checkbox" or "radio" or "switch" or "tab" or "option"
        or "menuitem" or "menuitemcheckbox" or "menuitemradio" or "treeitem";

    static bool HasScrollAncestor(Element element)
    {
        for (var e = element.Parent; e is not null; e = e.Parent)
            if (RenderPipeline.ScrollAxes(e) != 0) return true;
        return false;
    }

    static AccessibilityLiveRegion ComputeLiveRegion(Element element, string role, ulong names)
    {
        var live = Attr.AriaLive.Read(element, names)?.Trim().ToLowerInvariant();
        if (live == "assertive") return AccessibilityLiveRegion.Assertive;
        if (live == "polite") return AccessibilityLiveRegion.Polite;
        if (live == "off") return AccessibilityLiveRegion.Off;
        if (role is "alert" or "alertdialog") return AccessibilityLiveRegion.Assertive;
        if (role is "status" or "log" or "marquee" or "timer") return AccessibilityLiveRegion.Polite;
        return AccessibilityLiveRegion.Off;
    }

    static int? ComputeHeadingLevel(Element element, string role, ulong names)
    {
        if (role != "heading") return null;
        var aria = ParseInt(Attr.AriaLevel.Read(element, names));
        if (aria is not null) return aria;
        var tag = element.Tag;
        if (tag.Length == 2 && (tag[0] == 'h' || tag[0] == 'H') && tag[1] >= '1' && tag[1] <= '6')
            return tag[1] - '0';
        return 2; // ARIA 的 aria-level 默认值
    }

    static bool Truthy(string? value)
    {
        if (value is null) return false;
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return true; // HTML 布尔属性
        return !string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase);
    }

    static bool EqualsIgnoreCase(string? value, string expected) =>
        value is not null && string.Equals(value.Trim(), expected, StringComparison.OrdinalIgnoreCase);

    static int? ParseInt(string? value)
    {
        if (value is null) return null;
        return int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) ? result : null;
    }

    static string IdFor(Element element) => element.Id ?? "el-" + element.UniqueId.ToString(CultureInfo.InvariantCulture);

    // ------------------------------------------------------------ 平台快照

    /// <param name="boundsScale">
    /// 边界乘数：平台桥的快照用窗口客户区坐标，等于宿主的 <see cref="UIHost.ContentScale"/>；<see cref="CreateSnapshot"/> 保持内容坐标（1.0）。
    /// </param>
    AccessibilitySnapshot BuildSnapshotCore(double boundsScale = 1.0)
    {
        var nodes = new AccessibilityNodeSnapshot[_nodes.Count];
        for (int i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            var children = node.Children;
            string[] childIds = children.Count == 0 ? [] : new string[children.Count];
            for (int c = 0; c < childIds.Length; c++) childIds[c] = children[c].Id;
            nodes[i] = new AccessibilityNodeSnapshot
            {
                Id = node.Id,
                Role = node.Role,
                Name = node.Name,
                Description = node.Description,
                Value = node.Value,
                States = StateNames(node.State),
                Actions = ActionKinds(node.Actions),
                Bounds = UIHost.ScaleRect(node.Bounds, boundsScale),
                VisibleBounds = node.VisibleBounds is { } vb ? UIHost.ScaleRect(vb, boundsScale) : null,
                IsOffscreen = node.IsOffscreen,
                ParentId = node.Parent?.Id,
                ChildIds = childIds,
                LabelledBy = node.LabelledBy,
                Controls = node.Controls,
                DescribedBy = node.DescribedBy,
                LiveRegion = ToPlatformPoliteness(node.LiveRegion),
                HeadingLevel = node.HeadingLevel,
                PosInSet = node.PosInSet,
                SetSize = node.SetSize,
                Text = node.Text is { } text ? ToTextSnapshot(text) : null,
            };
        }
        return new AccessibilitySnapshot { Version = _version, RootId = _rootNode?.Id, Nodes = nodes };
    }

    static readonly IReadOnlyList<string> s_readOnly = Array.AsReadOnly<string>(["readonly"]);
    static readonly IReadOnlyList<AccessibilityActionKind> s_scrollOnly = Array.AsReadOnly<AccessibilityActionKind>([AccessibilityActionKind.ScrollIntoView]);

    static IReadOnlyList<string> StateNames(AccessibilityState state)
    {
        if (state == AccessibilityState.None) return Array.Empty<string>();
        if (state == AccessibilityState.ReadOnly) return s_readOnly;
        List<string> names = [with(capacity: System.Numerics.BitOperations.PopCount((uint)state))];
        if ((state & AccessibilityState.Disabled) != 0) names.Add("disabled");
        if ((state & AccessibilityState.Checked) != 0) names.Add("checked");
        if ((state & AccessibilityState.Mixed) != 0) names.Add("mixed");
        if ((state & AccessibilityState.Selected) != 0) names.Add("selected");
        if ((state & AccessibilityState.Expanded) != 0) names.Add("expanded");
        if ((state & AccessibilityState.Pressed) != 0) names.Add("pressed");
        if ((state & AccessibilityState.Invalid) != 0) names.Add("invalid");
        if ((state & AccessibilityState.Busy) != 0) names.Add("busy");
        if ((state & AccessibilityState.Hidden) != 0) names.Add("hidden");
        if ((state & AccessibilityState.Focused) != 0) names.Add("focused");
        if ((state & AccessibilityState.Required) != 0) names.Add("required");
        if ((state & AccessibilityState.ReadOnly) != 0) names.Add("readonly");
        if ((state & AccessibilityState.MultiSelectable) != 0) names.Add("multiselectable");
        if ((state & AccessibilityState.LiveRegion) != 0) names.Add("live");
        if ((state & AccessibilityState.Password) != 0) names.Add("password");
        return names;
    }

    static IReadOnlyList<AccessibilityActionKind> ActionKinds(AccessibilityAction actions)
    {
        if (actions == AccessibilityAction.None) return Array.Empty<AccessibilityActionKind>();
        if (actions == AccessibilityAction.ScrollIntoView) return s_scrollOnly;
        List<AccessibilityActionKind> list = [with(capacity: System.Numerics.BitOperations.PopCount((uint)actions))];
        if ((actions & AccessibilityAction.Invoke) != 0) list.Add(AccessibilityActionKind.Invoke);
        if ((actions & AccessibilityAction.Focus) != 0) list.Add(AccessibilityActionKind.Focus);
        if ((actions & AccessibilityAction.Toggle) != 0) list.Add(AccessibilityActionKind.Toggle);
        if ((actions & AccessibilityAction.SetValue) != 0) list.Add(AccessibilityActionKind.SetValue);
        if ((actions & AccessibilityAction.Increment) != 0) list.Add(AccessibilityActionKind.Increment);
        if ((actions & AccessibilityAction.Decrement) != 0) list.Add(AccessibilityActionKind.Decrement);
        if ((actions & AccessibilityAction.ScrollIntoView) != 0) list.Add(AccessibilityActionKind.ScrollIntoView);
        if ((actions & AccessibilityAction.Expand) != 0) list.Add(AccessibilityActionKind.Expand);
        if ((actions & AccessibilityAction.Collapse) != 0) list.Add(AccessibilityActionKind.Collapse);
        if ((actions & AccessibilityAction.ScrollForward) != 0) list.Add(AccessibilityActionKind.ScrollForward);
        if ((actions & AccessibilityAction.ScrollBackward) != 0) list.Add(AccessibilityActionKind.ScrollBackward);
        return list;
    }

    static AccessibilityTextSnapshot ToTextSnapshot(AccessibilityTextInfo text) => new()
    {
        Value = text.Value,
        SelectionStart = text.SelectionStart,
        SelectionEnd = text.SelectionEnd,
        SelectionAnchor = text.SelectionAnchor,
        SelectionFocus = text.SelectionFocus,
        SelectedText = text.SelectedText,
        IsComposing = text.IsComposing,
        CompositionText = text.CompositionText,
        CompositionStart = text.CompositionStart,
        CompositionSelectionStart = text.CompositionSelectionStart,
        CompositionSelectionEnd = text.CompositionSelectionEnd,
    };

    static AccessibilityPoliteness ToPlatformPoliteness(AccessibilityLiveRegion live) => live switch
    {
        AccessibilityLiveRegion.Polite => AccessibilityPoliteness.Polite,
        AccessibilityLiveRegion.Assertive => AccessibilityPoliteness.Assertive,
        _ => AccessibilityPoliteness.Off,
    };

    static AccessibilityAction FromActionKind(AccessibilityActionKind action) => action switch
    {
        AccessibilityActionKind.Invoke => AccessibilityAction.Invoke,
        AccessibilityActionKind.Focus => AccessibilityAction.Focus,
        AccessibilityActionKind.Toggle => AccessibilityAction.Toggle,
        AccessibilityActionKind.SetValue => AccessibilityAction.SetValue,
        AccessibilityActionKind.Increment => AccessibilityAction.Increment,
        AccessibilityActionKind.Decrement => AccessibilityAction.Decrement,
        AccessibilityActionKind.ScrollIntoView => AccessibilityAction.ScrollIntoView,
        AccessibilityActionKind.Expand => AccessibilityAction.Expand,
        AccessibilityActionKind.Collapse => AccessibilityAction.Collapse,
        AccessibilityActionKind.ScrollForward => AccessibilityAction.ScrollForward,
        AccessibilityActionKind.ScrollBackward => AccessibilityAction.ScrollBackward,
        _ => AccessibilityAction.None,
    };

    static AccessibilityAction ToActionFlag(AccessibilityActionKind action) => FromActionKind(action);
}
