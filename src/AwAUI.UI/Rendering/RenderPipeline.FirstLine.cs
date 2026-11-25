using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Text;

namespace AwAUI.UI;

// 行内格式化上下文第 3 期（design/27 §4 P3）：::first-line 与 ::first-letter（CSS Pseudo-Elements 4 §2）。只在 InlineFormattingEnabled 开启、
// 且样式表中有这两种伪元素的规则时生效（没有规则的页面不解析、不建表，零额外开销）。
//
//   - 适用范围：行内格式化上下文的根（块容器，见 EstablishesInlineContext）自己的第一个格式化行——它的第一个匿名段落，且之前没有块级盒。
//     与规范的出入：第一个在流内容是块级盒时，规范把首行（首字母）传给那个块的第一行，这里不传（不生效）；text 元素不支持。
//   - 样式：解析时以容器的计算样式为父样式（StyleEngine.Resolve(…, FirstLine / FirstLetter)）。首行只取规范允许的属性（字体、颜色、
//     letter / word-spacing、text-transform、line-height、text-shadow、text-decoration、背景色），其余声明被忽略。
//     行内后代在首行上应继承首行伪元素（「虚构标签序列」）：这里按「后代的值与容器相同（视为继承来的）时换成首行的值，后代自己设了不同的值时
//     保留」近似（TextStyle 级别，FirstLineStyler.Merge）。
//   - 首行的断点：浏览器按首行样式排第一行，第一行在哪里断开只取决于第一行内的内容。所以先用「全部文字换成首行样式」的布局按可用宽度断行，
//     取第一行的终点 E，再只把 [0, E) 换成首行样式（TextLayout.WithPrefixStyles，重新整形；结果按（布局, E）缓存，最近 4 个）。不需要迭代：
//     两次排版的第一行内容与样式完全相同。只有一行时直接用全部换样式的布局。宽度变化而 E 不变时复用缓存；E 变化时重新整形一次。
//   - 首字母：第一个文本节点中跳过可折叠的前导空白后，前导标点 + 一个字素簇 + 紧随的标点（Unicode Ps / Pe / Pi / Pf / Po）。它是一个行内盒
//     （ParagraphBuilder.PushStyle(style, edges)），背景、边框、内边距、外边距、vertical-align 等都像普通行内元素一样生效（装饰表中的
//     元素是帧管线私有的 ::first-letter 元素，命中归属包含首字母的行内元素）；float（首字下沉）与 initial-letter 不支持。
//     与规范的出入：首字母之前有原子行内盒、带文字的 ::before / ::after 或 inside 标记时不生效；首字母不跨越文本节点。
//   - 失效：容器的样式重算时一并解析两个伪元素的样式，变化时容器的布局标脏（所有匿名段落重建）。

/// <summary>容器（行内格式化上下文的根）的 <c>::first-line</c> / <c>::first-letter</c> 样式（侧表 <see cref="RenderPipeline"/>._inlinePseudo 的值）。</summary>
internal sealed class InlinePseudo
{
    /// <summary>首行的计算样式；没有起作用的规则时为 null。</summary>
    public ComputedStyle? FirstLine;

    /// <summary>首字母伪元素（样式在其 <see cref="RenderBox.Style"/>）；没有起作用的规则时为 null。</summary>
    public GeneratedContentElement? FirstLetter;

    /// <summary>首行段落共用的样式映射器（样式不变时跨重建复用，保留按宽度的缓存）。</summary>
    public FirstLineStyler? Styler;
}

/// <summary>
/// 段落的首行样式（<see cref="TextParagraph.FirstLine"/>）：把文本样式映射为首行样式，并按可用宽度给出「第一行换成首行样式」的布局。
/// </summary>
internal sealed class FirstLineStyler
{
    public FirstLineStyler(TextStyle root, TextStyle firstLine, Color background)
    {
        Root = root;
        FirstLineStyle = firstLine;
        Background = background;
        Map = MapStyle;
    }

    /// <summary>段落根（容器）的文本样式与首行的文本样式。</summary>
    public readonly TextStyle Root, FirstLineStyle;

    /// <summary>首行的背景色（透明时不画）。</summary>
    public readonly Color Background;

    /// <summary>样式映射（<see cref="TextLayout.WithPrefixStyles"/> 的参数；同一输入返回同一实例）。</summary>
    public readonly Func<TextStyle, TextStyle> Map;

    // TextStyle 没有重写 Equals：按引用查找
    readonly Dictionary<TextStyle, TextStyle> _map = new();
    const int MaxMapEntries = 256;

    TextStyle MapStyle(TextStyle s)
    {
        if (_map.TryGetValue(s, out var m)) return m;
        m = Merge(s, Root, FirstLineStyle, overlayWins: false);
        if (_map.Count >= MaxMapEntries) _map.Clear();
        _map[s] = m;
        return m;
    }

    TextLayout? _allSource, _all;
    readonly (TextLayout Source, int End, TextLayout Result)[] _recent = new (TextLayout, int, TextLayout)[MaxRecent];
    int _recentCount;
    const int MaxRecent = 4;

    /// <summary>
    /// <paramref name="source"/>（不含首行样式的布局）在内容宽度 <paramref name="width"/> 下的首行布局：第一行的文字换成首行样式。
    /// 同一来源与同一首行终点返回同一实例。
    /// </summary>
    public TextLayout Apply(TextLayout source, float width)
    {
        if (source.Text.Length == 0) return source;
        int end = FirstLineEnd(source, width);
        if (end >= source.Text.Length) return All(source);
        TextLayout? previous = null;
        for (int i = 0; i < _recentCount; i++)
        {
            var r = _recent[i];
            if (r.End != end) continue;
            if (ReferenceEquals(r.Source, source))
            {
                if (i > 0)
                {
                    Array.Copy(_recent, 0, _recent, 1, i);
                    _recent[0] = r;
                }
                return r.Result;
            }
            previous ??= r.Result;
        }
        var result = source.WithPrefixStyles(end, Map, previous);
        int n = Math.Min(_recentCount, MaxRecent - 1);
        Array.Copy(_recent, 0, _recent, 1, n);
        _recent[0] = (source, end, result);
        _recentCount = n + 1;
        return result;
    }

    /// <summary>全部文字换成首行样式的布局（按来源缓存；只有绘制属性不同（悬停换色等）时复用上一次的整形结果）。</summary>
    TextLayout All(TextLayout source)
    {
        if (!ReferenceEquals(_allSource, source))
        {
            _all = source.WithPrefixStyles(int.MaxValue, Map, _all);
            _allSource = source;
        }
        return _all!;
    }

    /// <summary>长段落探测首行断点时整形的前缀长度（不够时按 4 倍增长）。</summary>
    const int ProbeLength = 512;

    readonly (TextLayout Source, int Length, TextLayout Probe)[] _probes = new (TextLayout, int, TextLayout)[2];

    /// <summary>
    /// 首行样式下第一行的终点。长段落只整形一段前缀（<see cref="TextLayout.PrefixWithStyles"/>）：前缀排出至少三行时，第一行与第二行都完整地
    /// 落在前缀之内，第一行的断点与整段排版相同；否则加长前缀，直到整段（不限宽度、text-wrap: balance 时直接排整段）。
    /// </summary>
    int FirstLineEnd(TextLayout source, float width)
    {
        int len = source.Text.Length;
        if (len > ProbeLength && !float.IsPositiveInfinity(width) && !float.IsNaN(width) && source.Style.TextWrapStyle != TextWrapStyle.Balance)
        {
            for (int k = ProbeLength; k < len; k = k > len / 4 ? len : k * 4)
            {
                var probe = Probe(source, k);
                probe.Layout(width + TextParagraph.WidthSlack);
                if (probe.LineCount >= 3) return probe.GetLine(0).EndOffset;
            }
        }
        var all = All(source);
        all.Layout(width + TextParagraph.WidthSlack);
        return all.LineCount > 0 ? all.GetLine(0).EndOffset : len;
    }

    TextLayout Probe(TextLayout source, int length)
    {
        for (int i = 0; i < _probes.Length; i++)
            if (ReferenceEquals(_probes[i].Source, source) && _probes[i].Length == length) return _probes[i].Probe;
        var probe = source.PrefixWithStyles(length, Map);
        _probes[1] = _probes[0];
        _probes[0] = (source, length, probe);
        return probe;
    }

    // ------------------------------------------------------------ 样式合并

    /// <summary>
    /// 合并文本样式。<paramref name="overlayWins"/> 为 false（首行，最外层的虚构行内盒）：<paramref name="inner"/> 的某项与段落根相同（视为继承来的）
    /// 时取 <paramref name="overlay"/> 的，否则保留 inner 的。为 true（首字母，最内层）：overlay 的某项与根不同（伪元素自己设置了）时取 overlay 的，
    /// 否则保留 inner 的。装饰线取并集；首字母的基线偏移叠加在 inner 上。
    /// </summary>
    internal static TextStyle Merge(TextStyle inner, TextStyle root, TextStyle overlay, bool overlayWins)
    {
        bool Take<T>(T i, T r, T o, Func<T, T, bool> eq) => overlayWins ? !eq(o, r) : eq(i, r);
        static bool Eq<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);
        bool families = Take(inner.FontFamilies, root.FontFamilies, overlay.FontFamilies, SameList);
        bool size = Take(inner.FontSize, root.FontSize, overlay.FontSize, Eq);
        bool weight = Take(inner.FontWeight, root.FontWeight, overlay.FontWeight, Eq);
        bool style = Take(inner.FontStyle, root.FontStyle, overlay.FontStyle, Eq);
        bool stretch = Take(inner.FontStretch, root.FontStretch, overlay.FontStretch, Eq);
        bool color = overlayWins
            ? !overlay.Color.Equals(root.Color) || !Equals(overlay.Foreground, root.Foreground)
            : inner.Color.Equals(root.Color) && Equals(inner.Foreground, root.Foreground);
        bool letter = Take(inner.LetterSpacing, root.LetterSpacing, overlay.LetterSpacing, Eq);
        bool word = Take(inner.WordSpacing, root.WordSpacing, overlay.WordSpacing, Eq);
        bool lineHeight = Take(inner.LineHeight, root.LineHeight, overlay.LineHeight, Eq);
        bool transform = Take(inner.TextTransform, root.TextTransform, overlay.TextTransform, Eq);
        bool shadows = Take(inner.Shadows, root.Shadows, overlay.Shadows, SameList);
        bool features = Take(inner.Features, root.Features, overlay.Features, SameList);
        bool variation = Take(inner.Variation, root.Variation, overlay.Variation, Eq);
        // 装饰：线取并集；样式 / 颜色 / 粗细取「自己有装饰」的一方（首字母优先自己的，首行优先内层的）
        var lines = inner.Decoration | overlay.Decoration;
        bool decoFromOverlay = overlayWins
            ? (overlay.Decoration & ~root.Decoration) != 0 || (overlay.Decoration != TextDecorationLine.None && inner.Decoration == TextDecorationLine.None)
            : inner.Decoration == TextDecorationLine.None || (inner.Decoration == root.Decoration && (overlay.Decoration & ~root.Decoration) != 0);
        var d = decoFromOverlay ? overlay : inner;
        bool underline = Take(inner.UnderlineOffset, root.UnderlineOffset, overlay.UnderlineOffset, Eq);
        bool position = Take(inner.UnderlinePosition, root.UnderlinePosition, overlay.UnderlinePosition, Eq);
        return new TextStyle
        {
            FontFamilies = families ? overlay.FontFamilies : inner.FontFamilies,
            FontSize = size ? overlay.FontSize : inner.FontSize,
            FontWeight = weight ? overlay.FontWeight : inner.FontWeight,
            FontStyle = style ? overlay.FontStyle : inner.FontStyle,
            FontStretch = stretch ? overlay.FontStretch : inner.FontStretch,
            Color = color ? overlay.Color : inner.Color,
            Foreground = color ? overlay.Foreground : inner.Foreground,
            Decoration = lines,
            DecorationColor = lines == TextDecorationLine.None ? null : d.DecorationColor,
            DecorationStyle = d.DecorationStyle,
            DecorationThickness = d.DecorationThickness,
            UnderlineOffset = underline ? overlay.UnderlineOffset : inner.UnderlineOffset,
            UnderlinePosition = position ? overlay.UnderlinePosition : inner.UnderlinePosition,
            Shadows = shadows ? overlay.Shadows : inner.Shadows,
            BaselineShift = overlayWins ? inner.BaselineShift + overlay.BaselineShift : inner.BaselineShift,
            LetterSpacing = letter ? overlay.LetterSpacing : inner.LetterSpacing,
            WordSpacing = word ? overlay.WordSpacing : inner.WordSpacing,
            LineHeight = lineHeight ? overlay.LineHeight : inner.LineHeight,
            TextTransform = transform ? overlay.TextTransform : inner.TextTransform,
            Locale = inner.Locale,
            Features = features ? overlay.Features : inner.Features,
            Variation = variation ? overlay.Variation : inner.Variation,
        };
    }

    static bool SameList<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        int na = a?.Count ?? 0, nb = b?.Count ?? 0;
        if (na != nb) return false;
        var cmp = EqualityComparer<T>.Default;
        for (int i = 0; i < na; i++)
            if (!cmp.Equals(a![i], b![i])) return false;
        return true;
    }
}

public sealed partial class RenderPipeline
{
    /// <summary>有 <c>::first-line</c> / <c>::first-letter</c> 起作用的容器（样式阶段登记，样式不再匹配或元素离开树时移除）。</summary>
    readonly Dictionary<Element, InlinePseudo> _inlinePseudo = new();

    /// <summary>
    /// 容器样式重算之后（<see cref="UpdatePseudoElements"/>）：解析首行 / 首字母的样式，变化时容器的布局标脏（匿名段落重建）。
    /// 只在开启行内格式化、且样式表中有这两种伪元素的规则（或容器已有登记）时调用。
    /// </summary>
    void UpdateInlinePseudo(Element e, RenderBox box, ComputedStyle style)
    {
        var inv = _invalidation;
        bool applies = style.Display != CssDisplay.None && EstablishesInlineContext(style) && e is not (TextElement or InputElement or ReplacedElement);
        ComputedStyle? fl = null, letter = null;
        if (applies)
        {
            var view = box.GetView(this);
            if (inv.UsesFirstLine && ResolvePseudo(view, style, PseudoElementKind.FirstLine) is { } a && FirstLineMatters(a, style)) fl = a;
            if (inv.UsesFirstLetter && ResolvePseudo(view, style, PseudoElementKind.FirstLetter) is { } b && FirstLetterMatters(b, style)) letter = b;
        }
        _inlinePseudo.TryGetValue(e, out var state);
        if (fl is null && letter is null)
        {
            if (state is null) return;
            ReleaseInlinePseudo(state);
            _inlinePseudo.Remove(e);
            e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
            return;
        }
        if (state is null) _inlinePseudo[e] = state = new InlinePseudo();
        bool changed = !SamePseudoStyle(state.FirstLine, fl);
        state.FirstLine = fl;
        var g = state.FirstLetter;
        if (letter is null)
        {
            if (g is not null)
            {
                ReleaseInlinePseudo(state);
                changed = true;
            }
        }
        else
        {
            if (g is null)
            {
                g = state.FirstLetter = new GeneratedContentElement(e, PseudoElementKind.FirstLetter);
                changed = true;
            }
            g._root = e._root;
            var gb = RenderBox.Get(g);
            gb.Kind = BoxKind.Inline;
            if (!SamePseudoStyle(gb.Style, letter)) changed = true;
            gb.Style = letter;
        }
        if (changed) e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    static bool SamePseudoStyle(ComputedStyle? a, ComputedStyle? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && ComputedStyle.Diff(a, b) == StyleDifference.None);

    void ReleaseInlinePseudo(InlinePseudo state)
    {
        if (state.FirstLetter is { } g)
        {
            g.BackgroundImages?.Release();
            g._root = null;
        }
        state.FirstLetter = null;
        state.Styler = null;
    }

    /// <summary>首行样式是否有可见的作用：允许的继承属性与容器不同，或者有背景色 / 文本装饰（不继承，初始值没有作用）。</summary>
    static bool FirstLineMatters(ComputedStyle fl, ComputedStyle parent) =>
        !ReferenceEquals(fl.FontGroup, parent.FontGroup) && !fl.FontGroup.Equals(parent.FontGroup)
        || TextGroupDiffers(fl, parent)
        || !fl.ResolveColor(fl.BackgroundColor).IsTransparent || fl.TextDecorationLine != CssTextDecorationLine.None;

    static bool TextGroupDiffers(ComputedStyle a, ComputedStyle b)
    {
        if (ReferenceEquals(a.TextGroup, b.TextGroup)) return false;
        var x = a.TextGroup;
        var y = b.TextGroup;
        return !x.Color.Equals(y.Color) || TextLayoutChanged(x, y) || TextPaintChanged(x, y) || !a.LineHeight.Equals(b.LineHeight);
    }

    /// <summary>首字母样式是否有可见的作用：继承属性与容器不同，或者有盒属性（背景、边框、内外边距）、装饰、vertical-align。</summary>
    static bool FirstLetterMatters(ComputedStyle s, ComputedStyle parent) =>
        FirstLineMatters(s, parent) || PaintsInlineBox(s) || InlineDecoration.HasSpacingOf(s, BoxPainter.GetBorderWidths(s, 1))
        || s.VerticalAlign.Kind != CssVerticalAlignKind.Baseline || PaintsInlineOutline(s);

    /// <summary>离开树的容器的登记（<see cref="PruneGeneratedContent"/> 调用）。</summary>
    void PruneInlinePseudo()
    {
        if (_inlinePseudo.Count == 0) return;
        List<Element>? stale = null;
        foreach (var kv in _inlinePseudo)
            if (!kv.Key.IsAttached || !ReferenceEquals(kv.Key.Root, _root)) (stale ??= new()).Add(kv.Key);
        if (stale is null) return;
        foreach (var e in stale)
        {
            ReleaseInlinePseudo(_inlinePseudo[e]);
            _inlinePseudo.Remove(e);
        }
    }

    // ------------------------------------------------------------ 段落构建

    /// <summary>当前片段是容器的首行段落时容器的首行 / 首字母状态；否则为 null。</summary>
    InlinePseudo? _segPseudo;

    /// <summary>首字母还没有找到（当前片段是首行段落、有首字母规则、之前没有别的内容）。</summary>
    bool _letterPending;

    /// <summary>开始一个片段：它是不是容器的首行段落（之前没有块级盒，且是第一个片段）。</summary>
    void BeginSegmentPseudo()
    {
        _segPseudo = null;
        _letterPending = false;
        if (_inlinePseudo.Count == 0 || _flowBlockSeen || _flowAnonIndex != 1 || !_inlinePseudo.TryGetValue(_flowContainer, out var state)) return;
        _segPseudo = state;
        _letterPending = state.FirstLetter is not null;
    }

    /// <summary>片段中出现了不是文本节点的内容（原子盒、伪元素文字、标记）：首字母不再适用。</summary>
    void NoteNonTextContent() => _letterPending = false;

    /// <summary>
    /// 追加文本节点的文字；首字母待定时在其中找首字母（前导标点 + 一个字素簇 + 紧随的标点），把它作为首字母伪元素的行内盒加入。
    /// <paramref name="innerStyle"/> / <paramref name="innerCs"/> 是包含该文字的最内层行内元素的文本样式与计算样式（段落根时为容器的），
    /// <paramref name="owner"/> 是它（命中归属），<paramref name="depth"/> 是文字的嵌套深度。
    /// </summary>
    void AddSegmentText(string text, TextStyle innerStyle, ComputedStyle innerCs, Element owner, int depth)
    {
        var seg = _seg!;
        if (!_letterPending || text.Length == 0)
        {
            seg.AddText(text);
            return;
        }
        int start = 0;
        var ws = _flowStyle.WhiteSpace;
        bool collapse = ws is CssWhiteSpace.Normal or CssWhiteSpace.Nowrap or CssWhiteSpace.PreLine;
        while (start < text.Length && (text[start] is ' ' or '\t' or '\n' or '\r' or '\f') && collapse) start++;
        if (start >= text.Length)
        {
            seg.AddText(text);
            return;
        }
        int end = FirstLetterEnd(text, start);
        _letterPending = false;
        if (end <= start || _segPseudo?.FirstLetter is not { Render.Style: { } ls } g)
        {
            seg.AddText(text);
            return;
        }
        if (start > 0) seg.AddText(text.AsSpan(0, start));
        // 首字母的文本样式：自己设置的属性覆盖包含它的行内元素的，其余沿用（见 FirstLineStyler.Merge）
        var root = _textStyles.Get(_flowStyle, 1f, DecorationInfo.Propagated(_flowContainer));
        var own = _textStyles.Get(ls, 1f, default, TextStyleMapper.BaselineShiftOf(ls, innerCs));
        var ts = FirstLineStyler.Merge(innerStyle, root, own, overlayWins: true);
        PushInlineBox(seg, g, owner, ls, ts, depth, openStart: false);
        if (ls.FontSize > _maxFontSize) _maxFontSize = ls.FontSize;
        _segContent = true;
        seg.AddText(text.AsSpan(start, end - start));
        seg.Pop();
        if (end < text.Length) seg.AddText(text.AsSpan(end));
    }

    /// <summary>
    /// 首字母的终点（CSS Pseudo-Elements 4 §2.2.1）：从 <paramref name="start"/> 起的前导标点、一个字素簇（字母、数字或其他非空白字符）、
    /// 紧随的标点。没有这样的字符时返回 <paramref name="start"/>。
    /// </summary>
    static int FirstLetterEnd(string text, int start)
    {
        int i = start;
        while (i < text.Length && IsLetterPunctuation(text, i)) i += char.IsSurrogatePair(text, i) ? 2 : 1;
        if (i >= text.Length || char.IsWhiteSpace(text[i])) return start;
        i = NextGrapheme(text, i);
        while (i < text.Length && IsLetterPunctuation(text, i)) i += char.IsSurrogatePair(text, i) ? 2 : 1;
        return i;
    }

    static bool IsLetterPunctuation(string text, int i) => char.GetUnicodeCategory(text, i) is
        System.Globalization.UnicodeCategory.OpenPunctuation or System.Globalization.UnicodeCategory.ClosePunctuation
        or System.Globalization.UnicodeCategory.InitialQuotePunctuation or System.Globalization.UnicodeCategory.FinalQuotePunctuation
        or System.Globalization.UnicodeCategory.OtherPunctuation;

    /// <summary>从 <paramref name="i"/> 起一个字素簇的终点（基本字符 + 组合记号 / 变体选择符 / ZWJ 序列的近似）。</summary>
    static int NextGrapheme(string text, int i)
    {
        i += char.IsSurrogatePair(text, i) ? 2 : 1;
        while (i < text.Length)
        {
            var c = char.GetUnicodeCategory(text, i);
            if (c is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark
                or System.Globalization.UnicodeCategory.EnclosingMark || text[i] is >= '︀' and <= '️')
            {
                i += char.IsSurrogatePair(text, i) ? 2 : 1;
                continue;
            }
            if (text[i] == '‍' && i + 1 < text.Length)
            {
                i++;
                i += char.IsSurrogatePair(text, i) ? 2 : 1;
                continue;
            }
            break;
        }
        return i;
    }

    /// <summary>
    /// 结束首行段落：换上首行样式映射器（容器的首行样式与段落根的文本样式都没变时沿用旧的，保留按宽度的缓存）。返回首行样式是否变了
    /// （段落的度量随之变化，布局节点要标脏）。
    /// </summary>
    bool UpdateFirstLine(TextParagraph para)
    {
        var old = para.FirstLine;
        FirstLineStyler? styler = null;
        if (_segPseudo is { FirstLine: { } fl } state)
        {
            var decoration = DecorationInfo.Propagated(_flowContainer);
            var root = _textStyles.Get(_flowStyle, 1f, decoration);
            var flts = _textStyles.Get(fl, 1f, DecorationInfo.Combine(DecorationInfo.Of(_flowStyle), decoration));
            var bg = fl.ResolveColor(fl.BackgroundColor);
            styler = state.Styler is { } s && ReferenceEquals(s.Root, root) && ReferenceEquals(s.FirstLineStyle, flts) && s.Background.Equals(bg)
                ? s
                : state.Styler = new FirstLineStyler(root, flts, bg);
            if (fl.FontSize > para.MaxFontSize) para.MaxFontSize = fl.FontSize;
        }
        _segPseudo = null;
        _letterPending = false;
        if (ReferenceEquals(old, styler)) return false;
        para.FirstLine = styler;
        return true;
    }

    /// <summary>几何遍历：首行段落按最终的内容宽度换上首行布局；变了时段落重绘、行内元素的边界重算。</summary>
    void ApplyInlineFirstLine(RenderBox b)
    {
        if (b.Paragraph is not { FirstLine: not null } para || !para.ApplyFirstLine(b.ContentWidth)) return;
        b.Element.MarkDirtyQuiet(ElementDirtyFlags.Paint);
        if (!b.InlineBoundsStale)
        {
            b.InlineBoundsStale = true;
            _inlineBoundsPending.Add(b);
        }
    }

    readonly List<LineFragment> _firstLineFragments = new();

    /// <summary>首行的背景色：第一行中首行文字的片段（内容区高度），画在行内盒装饰之下。</summary>
    void PaintFirstLineBackground(TextParagraph para, TextLayout tl, Point origin)
    {
        if (para.FirstLine is not { } fl || fl.Background.IsTransparent || tl.LineCount == 0 || _dc is not { } dc) return;
        var line = tl.GetLine(0);
        var frags = _firstLineFragments;
        frags.Clear();
        tl.GetRangeFragments(new TextRange(line.StartOffset, line.EndOffset), frags);
        dc.Save();
        dc.Translate(origin.X, origin.Y);
        foreach (var f in frags)
            if (f.Line == 0 && f.Right > f.Left) dc.FillRect(SnapRect(Rect.FromLTRB(f.Left, f.ContentTop, f.Right, f.ContentBottom)), fl.Background);
        dc.Restore();
        frags.Clear();
    }
}
