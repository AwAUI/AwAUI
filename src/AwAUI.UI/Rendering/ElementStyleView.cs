using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Selectors;
using CssPseudoStates = AwAUI.Css.Selectors.PseudoStates;

namespace AwAUI.UI;

/// <summary>
/// <see cref="RenderBox"/> 直接实现 CSS 引擎的 <see cref="StyleElement"/> 视图（零独立适配器分配，每元素省去 104 B）。
/// </summary>
internal sealed partial class RenderBox
{
    static RenderBox? Of(Element? e, RenderPipeline pipeline) =>
        e is null ? null : Get(e).GetView(pipeline);

    public override string Tag => Element.Tag;

    public override string? Id => Element.Id;

    public override IReadOnlyList<string> Classes => Element.Classes;

    public override bool HasClass(string name) => Element.HasClass(name);

    /// <summary>元素的 class 数组按 class 文本共享、从不原地修改且无重复（见 <see cref="Element.SetClasses"/>）。</summary>
    public override bool HasStableClasses => true;

    public override string? GetAttribute(string name) => Element.GetAttribute(name);

    public override ulong AttributeNameFilter => Element.AttributeNameFilter;

    public override StyleElement? Parent => Of(Element.Parent, _pipeline!);

    public override StyleElement? PreviousSibling => Of(Element.PreviousElementSibling, _pipeline!);

    public override StyleElement? NextSibling => Of(Element.NextElementSibling, _pipeline!);

    /// <summary>第一个元素子节点（跳过文本节点）：<c>:has()</c> 经它与 <see cref="NextSibling"/> 遍历后代。</summary>
    public override StyleElement? FirstChild
    {
        get
        {
            var ch = Element.Children;
            for (int i = 0; i < ch.Count; i++)
                if (!ch[i].IsTextNode) return Of(ch[i], _pipeline!);
            return null;
        }
    }

    /// <summary>上一次样式计算的结果（容器查询从祖先读取 <c>container-type / container-name</c> 与字号）。</summary>
    public override ComputedStyle? CurrentStyle => MaterializeLeaf();

    /// <summary>
    /// 作为查询容器的内容盒尺寸：上一次布局的结果（未对齐的内容盒）。还没有布局、或不生成盒（display:none）时返回 false。
    /// </summary>
    public override bool TryGetContainerSize(out float width, out float height)
    {
        if (HasBox && Layout is not null)
        {
            width = ContentWidth;
            height = ContentHeight;
            return true;
        }
        width = height = 0;
        return false;
    }

    /// <summary>
    /// HTML 表现提示：<c>img</c> / <c>svg</c> 的 <c>width</c> / <c>height</c> 属性映射为 <c>width</c>、<c>height</c>，两者都给出时
    /// 另加 <c>aspect-ratio: auto w / h</c>（HTML §15.4.3「映射到 aspect-ratio 的属性」）。
    /// </summary>
    public override CssInlineStyle? PresentationalHints =>
        !Element.MayHavePresentationalHint ? null
            : Element is ReplacedElement r
                ? r.PresentationalHintText is { } text ? _pipeline!.GetInlineStyle(text, Element) : null
                : (ElementStyleView.ListHintText(Element) ?? (_pipeline!.TableLayoutEnabled ? ElementStyleView.TableHintText(Element) : null)) is { } hint
                    ? _pipeline!.GetInlineStyle(hint, Element) : null;

    /// <summary>表单与文档状态伪类（<see cref="StyleElement.MatchesStatePseudoClass"/>），按元素类型与属性求值。</summary>
    public override bool MatchesStatePseudoClass(PseudoClass pseudoClass) => StatePseudoClasses.Matches(Element, pseudoClass);

    /// <summary><c>:dir()</c>：最近的带 <c>dir</c> 属性（ltr / rtl）的祖先（含自身）决定方向，默认 ltr。</summary>
    public override StyleDirection Direction
    {
        get
        {
            int guard = 0;
            for (var e = Element; e is not null && guard < 4096; e = e.Parent, guard++)
            {
                var dir = e.GetAttribute("dir");
                if (dir is null) continue;
                if (string.Equals(dir, "rtl", StringComparison.OrdinalIgnoreCase)) return StyleDirection.Rtl;
                if (string.Equals(dir, "ltr", StringComparison.OrdinalIgnoreCase)) return StyleDirection.Ltr;
            }
            return StyleDirection.Ltr;
        }
    }

    /// <summary><c>:lang()</c>：元素自身的 <c>lang</c> 属性。</summary>
    public override string? Language => Element.GetAttribute("lang");

    /// <summary>两个枚举的位定义相同（见 <see cref="UI.PseudoStates"/> 的说明），直接按位转换。</summary>
    public override CssPseudoStates States => (CssPseudoStates)(int)Element.States;

    public override bool IsEmpty => Element.IsEmpty;

    public override bool CanBeDisabled => Element.CanBeDisabled;

    public override bool IsRoot => Element.Parent is null;

    public override IReadOnlyList<string> Parts => Element.Parts;

    /// <summary>
    /// <c>::part()</c> 的宿主：暴露部件的组件所在的那个元素，即最近的、由另一个组件产出的祖先元素
    /// （<c>.toolbar::part(label)</c> 中的 <c>.toolbar</c> 是包含该组件的元素）。
    /// </summary>
    public override StyleElement? PartHost
    {
        get
        {
            var owner = Element.Owner;
            for (var p = Element.Parent; p is not null; p = p.Parent)
                if (!ReferenceEquals(p.Owner, owner)) return Of(p, _pipeline!);
            return null;
        }
    }

    /// <summary>内联样式：DevTools 的修改（<see cref="RenderBox.InlineOverride"/>）优先于元素自身的文本。</summary>
    public override CssInlineStyle? InlineStyle =>
        (InlineOverride ?? Element.InlineStyle) is { Length: > 0 } text
            ? _pipeline!.GetInlineStyle(text, Element, cacheable: InlineOverride is null && !Element.IsDynamicInlineStyle)
            : null;

    public override bool IsPlainForStyleSharing => Element.IsPlainForStyleSharing && InlineOverride is null;

    public override bool CanPreMatchShare => Element.CanPreMatchShare && InlineOverride is null;

    public override string? StyleScope => Element.Scope;

    public override void GetStyleSharingExtras(
        out IReadOnlyList<KeyValuePair<string, string>>? attributes,
        out int role,
        out string? ariaLabel,
        out int? tabIndex) =>
        Element.GetStyleSharingExtras(out attributes, out role, out ariaLabel, out tabIndex);

    public override int GetChildIndex() => Element.GetChildIndex();

    public override int GetChildIndexFromEnd() => Element.GetChildIndexFromEnd();
}

/// <summary>HTML 表现提示辅助方法（供 <see cref="RenderBox"/> 与表格/列表失效判定共用）。</summary>
internal static class ElementStyleView
{
    /// <summary>有 width / height 表现提示的表格元素（HTML §15.3.9）。</summary>
    internal static bool IsTableHintTag(string tag) =>
        tag.Equals("table", StringComparison.OrdinalIgnoreCase) || tag.Equals("td", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("th", StringComparison.OrdinalIgnoreCase) || tag.Equals("col", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("colgroup", StringComparison.OrdinalIgnoreCase) || tag.Equals("tr", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("thead", StringComparison.OrdinalIgnoreCase) || tag.Equals("tbody", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("tfoot", StringComparison.OrdinalIgnoreCase);

    internal static string? TableHintText(Element e)
    {
        var tag = e.Tag;
        bool cellOrTable = tag.Equals("table", StringComparison.OrdinalIgnoreCase) || tag.Equals("td", StringComparison.OrdinalIgnoreCase)
            || tag.Equals("th", StringComparison.OrdinalIgnoreCase);
        bool column = tag.Equals("col", StringComparison.OrdinalIgnoreCase) || tag.Equals("colgroup", StringComparison.OrdinalIgnoreCase);
        bool row = !cellOrTable && !column && IsTableHintTag(tag);
        if (!cellOrTable && !column && !row) return null;
        string? width = cellOrTable || column ? ParseDimension(e.GetAttribute("width"), ignoreZero: cellOrTable) : null;
        string? height = cellOrTable || row ? ParseDimension(e.GetAttribute("height"), ignoreZero: cellOrTable) : null;
        if (width is null && height is null) return null;
        if (width is null) return "height:" + height;
        return height is null ? "width:" + width : "width:" + width + ";height:" + height;
    }

    internal static string? ParseDimension(string? s, bool ignoreZero)
    {
        if (s is null) return null;
        int i = 0;
        while (i < s.Length && s[i] is ' ' or '\t' or '\n' or '\f' or '\r') i++;
        int start = i;
        while (i < s.Length && s[i] is >= '0' and <= '9') i++;
        if (i == start) return null;
        if (i < s.Length && s[i] == '.')
        {
            int frac = i + 1;
            while (frac < s.Length && s[frac] is >= '0' and <= '9') frac++;
            if (frac > i + 1) i = frac;
        }
        if (!double.TryParse(s.Substring(start, i - start), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)
            || double.IsInfinity(v))
            return null;
        if (ignoreZero && v == 0) return null;
        v = Math.Min(v, 1e7);
        string num = v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        return i < s.Length && s[i] == '%' ? num + "%" : num + "px";
    }

    internal static string? ListHintText(Element e)
    {
        var tag = e.Tag;
        if (string.Equals(tag, "ol", StringComparison.OrdinalIgnoreCase))
        {
            bool reversed = e.GetAttribute("reversed") is not null;
            long? start = ParseHtmlInteger(e.GetAttribute("start"));
            if (reversed)
                return start is long rs ? "counter-reset:reversed(list-item) " + Clamp(rs + 1) : "counter-reset:reversed(list-item)";
            return start is long s ? "counter-reset:list-item " + Clamp(s - 1) : null;
        }
        if (string.Equals(tag, "li", StringComparison.OrdinalIgnoreCase) && ParseHtmlInteger(e.GetAttribute("value")) is long v)
            return "counter-set:list-item " + Clamp(v);
        return null;

        static string Clamp(long x) => Math.Max(int.MinValue, Math.Min(int.MaxValue, x)).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    static long? ParseHtmlInteger(string? s)
    {
        if (s is null) return null;
        int i = 0;
        while (i < s.Length && s[i] is ' ' or '\t' or '\n' or '\f' or '\r') i++;
        bool negative = false;
        if (i < s.Length && s[i] is '-' or '+')
        {
            negative = s[i] == '-';
            i++;
        }
        if (i >= s.Length || s[i] is < '0' or > '9') return null;
        long v = 0;
        for (; i < s.Length && s[i] is >= '0' and <= '9'; i++)
            if (v < 1L << 40) v = v * 10 + (s[i] - '0');
        return negative ? -v : v;
    }
}
