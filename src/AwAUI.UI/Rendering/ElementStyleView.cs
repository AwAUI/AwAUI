using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Selectors;
using CssPseudoStates = AwAUI.Css.Selectors.PseudoStates;

namespace AwAUI.UI;

/// <summary>
/// 把 <see cref="Element"/> 呈现为 CSS 引擎的 <see cref="StyleElement"/>（design/07「Element ↔ StyleElement 适配」）。
/// 每个元素一个，懒创建并保存在 <see cref="RenderBox"/> 中；全部成员直接转发到元素，不复制状态。
/// 兄弟关系只计元素（跳过文本节点），与 <see cref="Element.PreviousElementSibling"/> 一致。
/// </summary>
internal sealed class ElementStyleView : StyleElement
{
    readonly Element _element;
    readonly RenderPipeline _pipeline;

    public ElementStyleView(Element element, RenderPipeline pipeline)
    {
        _element = element;
        _pipeline = pipeline;
    }

    public Element Element => _element;

    // ---------------- 帧管线为元素保存的伪元素与容器查询状态（RenderPipeline.Pseudo.cs / RenderPipeline.Containers.cs）

    /// <summary><c>::before</c> / <c>::after</c> 生成的盒；没有时为 null。</summary>
    internal GeneratedContentElement? Before, After;

    /// <summary>列表项的 <c>::marker</c>；不生成标记时为 null（RenderPipeline.Markers.cs）。</summary>
    internal GeneratedContentElement? Marker;

    /// <summary>输入框的 <c>::placeholder</c> / <c>::selection</c> 计算样式；没有相应规则时为 null。</summary>
    internal ComputedStyle? PlaceholderStyle, SelectionStyle;

    /// <summary>作为查询容器时上一次用于容器查询的内容盒尺寸（NaN 表示还没有记录）与 <c>container-type / container-name</c>。</summary>
    internal float QueryWidth = float.NaN, QueryHeight = float.NaN;
    internal ComputedStyle? QueryStyle;

    /// <summary>映射布局样式时加上的经典滚动条槽（RenderPipeline.Gutter.cs）与 <c>overflow: auto</c> 的滚动条是否出现。</summary>
    internal float GutterRight, GutterBottom, GutterLeft;
    internal bool AutoGutterX, AutoGutterY;

    static ElementStyleView? Of(Element? e, RenderPipeline pipeline) =>
        e is null ? null : RenderBox.Get(e).GetView(pipeline);

    public override string Tag => _element.Tag;

    public override string? Id => _element.Id;

    public override IReadOnlyList<string> Classes => _element.Classes;

    public override bool HasClass(string name) => _element.HasClass(name);

    public override string? GetAttribute(string name) => _element.GetAttribute(name);

    public override StyleElement? Parent => Of(_element.Parent, _pipeline);

    public override StyleElement? PreviousSibling => Of(_element.PreviousElementSibling, _pipeline);

    public override StyleElement? NextSibling => Of(_element.NextElementSibling, _pipeline);

    /// <summary>第一个元素子节点（跳过文本节点）：<c>:has()</c> 经它与 <see cref="NextSibling"/> 遍历后代。</summary>
    public override StyleElement? FirstChild
    {
        get
        {
            var ch = _element.Children;
            for (int i = 0; i < ch.Count; i++)
                if (!ch[i].IsTextNode) return Of(ch[i], _pipeline);
            return null;
        }
    }

    /// <summary>上一次样式计算的结果（容器查询从祖先读取 <c>container-type / container-name</c> 与字号）。</summary>
    public override ComputedStyle? CurrentStyle => _element.Render?.Style;

    /// <summary>
    /// 作为查询容器的内容盒尺寸：上一次布局的结果（未对齐的内容盒）。还没有布局、或不生成盒（display:none）时返回 false。
    /// </summary>
    public override bool TryGetContainerSize(out float width, out float height)
    {
        if (_element.Render is { HasBox: true, Layout: not null } box)
        {
            width = box.ContentWidth;
            height = box.ContentHeight;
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
        _element is ReplacedElement r
            ? r.PresentationalHintText is { } text ? _pipeline.GetInlineStyle(text, _element) : null
            : (ListHintText(_element) ?? (_pipeline.TableLayoutEnabled ? TableHintText(_element) : null)) is { } hint
                ? _pipeline.GetInlineStyle(hint, _element) : null;

    /// <summary>有 width / height 表现提示的表格元素（HTML §15.3.9）。</summary>
    internal static bool IsTableHintTag(string tag) =>
        tag.Equals("table", StringComparison.OrdinalIgnoreCase) || tag.Equals("td", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("th", StringComparison.OrdinalIgnoreCase) || tag.Equals("col", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("colgroup", StringComparison.OrdinalIgnoreCase) || tag.Equals("tr", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("thead", StringComparison.OrdinalIgnoreCase) || tag.Equals("tbody", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("tfoot", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 表格元素的表现提示（HTML §15.3.9，只在表格布局开启时）：<c>table</c>、<c>td</c>、<c>th</c> 的 <c>width</c> / <c>height</c>，
    /// <c>col</c>、<c>colgroup</c> 的 <c>width</c>，<c>tr</c> 与行组的 <c>height</c> 映射为同名 CSS 属性。属性值按 HTML「解析尺寸值」读取
    /// （数字为 px，后跟 <c>%</c> 为百分比）；table / td / th 的 0 忽略（「忽略零」）。
    /// </summary>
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

    /// <summary>
    /// HTML「解析尺寸值」：跳过前导空白，至少一位数字，可带小数部分；随后是 <c>%</c> 时为百分比，否则为 px。无效（或 <paramref name="ignoreZero"/> 时为 0）返回 null。
    /// </summary>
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

    /// <summary>
    /// 列表的表现提示（HTML §15.3.8）：<c>ol</c> 的 <c>start</c> / <c>reversed</c> 映射为 <c>counter-reset: list-item (start - 1)</c>
    /// 或 <c>counter-reset: reversed(list-item) (start + 1)</c>（没有 start 时初始值按项数推算）；<c>li</c> 的 <c>value</c> 映射为
    /// <c>counter-set: list-item value</c>。属性值按 HTML 的整数解析规则读取，无效时忽略。
    /// </summary>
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

    /// <summary>HTML「解析整数」：跳过前导空白，可选符号后至少一位数字，忽略其后的内容；无效时为 null。</summary>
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

    /// <summary>表单与文档状态伪类（<see cref="StyleElement.MatchesStatePseudoClass"/>），按元素类型与属性求值。</summary>
    public override bool MatchesStatePseudoClass(PseudoClass pseudoClass) => StatePseudoClasses.Matches(_element, pseudoClass);

    /// <summary><c>:dir()</c>：最近的带 <c>dir</c> 属性（ltr / rtl）的祖先（含自身）决定方向，默认 ltr。</summary>
    public override StyleDirection Direction
    {
        get
        {
            int guard = 0;
            for (var e = _element; e is not null && guard < 4096; e = e.Parent, guard++)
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
    public override string? Language => _element.GetAttribute("lang");

    /// <summary>两个枚举的位定义相同（见 <see cref="UI.PseudoStates"/> 的说明），直接按位转换。</summary>
    public override CssPseudoStates States => (CssPseudoStates)(int)_element.States;

    public override bool IsEmpty => _element.IsEmpty;

    public override bool CanBeDisabled => _element.CanBeDisabled;

    public override bool IsRoot => _element.Parent is null;

    public override IReadOnlyList<string> Parts => _element.Parts;

    /// <summary>
    /// <c>::part()</c> 的宿主：暴露部件的组件所在的那个元素，即最近的、由另一个组件产出的祖先元素
    /// （<c>.toolbar::part(label)</c> 中的 <c>.toolbar</c> 是包含该组件的元素）。
    /// </summary>
    public override StyleElement? PartHost
    {
        get
        {
            var owner = _element.Owner;
            for (var p = _element.Parent; p is not null; p = p.Parent)
                if (!ReferenceEquals(p.Owner, owner)) return Of(p, _pipeline);
            return null;
        }
    }

    /// <summary>内联样式：DevTools 的修改（<see cref="RenderBox.InlineOverride"/>）优先于元素自身的文本。</summary>
    public override CssInlineStyle? InlineStyle =>
        (_element.Render?.InlineOverride ?? _element.InlineStyle) is { Length: > 0 } text ? _pipeline.GetInlineStyle(text, _element) : null;

    public override int GetChildIndex() => _element.GetChildIndex();

    public override int GetChildIndexFromEnd() => _element.GetChildIndexFromEnd();

    public override string ToString() => _element.ToString();
}
