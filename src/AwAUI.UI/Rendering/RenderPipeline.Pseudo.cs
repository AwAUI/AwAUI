using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Css;
using AwAUI.Css.Animation;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.UI;

/// <summary>
/// <c>::before</c> / <c>::after</c> 生成的盒（CSS Generated Content 3 / CSS Pseudo-Elements 4）。它是帧管线私有的元素：
/// <see cref="Element.Parent"/> 是原始元素（继承、包含块链、裁剪链与事件冒泡都经过它），但不在原始元素的
/// <see cref="Element.Children"/> 中——协调器、选择器（<c>:first-child</c>、<c>:empty</c> ...）、焦点与 DevTools 的元素树都看不到它。
/// <para>
/// 原始元素是容器时它作为第一个 / 最后一个布局子节点（与 <c>display</c>、<c>position</c> 等属性一起像普通盒一样布局与绘制）；
/// 原始元素是段落（<c>text</c>、段落中的 <c>span</c>）时只把生成的文字以伪元素的样式加进段落。命中测试命中它时报告原始元素。
/// </para>
/// </summary>
internal sealed class GeneratedContentElement : Element
{
    public GeneratedContentElement(Element originating, PseudoElementKind kind)
        : base(kind switch
        {
            PseudoElementKind.Before => "::before", PseudoElementKind.Marker => "::marker", PseudoElementKind.FirstLetter => "::first-letter",
            PseudoElementKind.FirstLine => "::first-line", _ => "::after",
        })
    {
        Originating = originating;
        Kind = kind;
        _parent = originating;
        // 不经元素的脏标记（它不在子节点列表里，帧末的清理走不到它）：状态由下面的字段与原始元素的标记表达
        ClearDirty(ElementDirtyFlags.All);
    }

    /// <summary>原始元素。</summary>
    public Element Originating { get; }

    public PseudoElementKind Kind { get; }

    /// <summary><c>content</c> 求出的文字（字符串、<c>attr()</c>、引号）；空串表示没有文字的盒（装饰用）。</summary>
    public string Text = "";

    /// <summary>需要重新映射布局样式 / 重建段落。</summary>
    public bool LayoutDirty = true;

    /// <summary>只需要重建段落（颜色等绘制属性变化）。</summary>
    public bool PaintDirty;

    /// <summary><c>content</c> 用到了计数器（<c>counter()</c> / <c>counters()</c>）：文字由计数器阶段求出（RenderPipeline.Counters.cs）。</summary>
    public bool UsesCounters;

    /// <summary><c>::marker</c>：<c>list-style-position: outside</c>，放在原始元素的边框盒之外（RenderPipeline.Markers.cs）。</summary>
    public bool Outside;

    /// <summary>
    /// <c>::marker</c>（inside）：承载标记文字的段落——原始元素的第一个行内内容（裸文本、<c>text</c> / <c>span</c>、带文字的 <c>::before</c>，
    /// 或原始元素自身是段落）；没有时为 null，标记作为第一个块级布局子节点。
    /// </summary>
    public Element? Host;

    /// <summary>
    /// <c>::marker</c>：<c>content: normal</c> 且 <c>list-style-type</c> 为 disc / circle / square 时的符号（1 / 2 / 3，否则 0）。
    /// 有自己的盒时按几何图形绘制（不依赖字体是否含 •◦▪ 字形，与浏览器一致）；文字只用于排版宽度与并入段落的 inside 标记。
    /// </summary>
    public byte Symbol;

    /// <summary><c>::marker</c>：列表项 <c>list-style-image</c> 的 url 在图片缓存中的登记（RenderPipeline.MarkerImages.cs）。</summary>
    public MarkerImageSlot? ListImage;

    /// <summary><c>::marker</c>：最近一次构建段落时用来代替文字的图像；为 null 表示按文字（list-style-type）排版与绘制。</summary>
    public MarkerImageUse? ImageUse;

    public override string ToString() => Originating + Tag;
}

public sealed partial class RenderPipeline
{
    /// <summary>当前存在的伪元素盒（原始元素被移出树后清理）。</summary>
    readonly HashSet<GeneratedContentElement> _generated = new();
    readonly List<GeneratedContentElement> _generatedScratch = new();
    bool _pruneGenerated;

    /// <summary>当前存在的 <c>::before / ::after</c> 盒的数目（测试与 DevTools 用）。</summary>
    internal int GeneratedBoxCount => _generated.Count;

    /// <summary>元素的 <c>::before</c> / <c>::after</c> 盒（没有时为 null）。</summary>
    internal (GeneratedContentElement? Before, GeneratedContentElement? After) GetGenerated(Element e)
    {
        if (_generated.Count == 0 || e is GeneratedContentElement or AnonymousBlockElement || e.IsTextNode || e.Render is not { } box) return (null, null);
        var view = box.GetView(this);
        return (view.Before, view.After);
    }

    /// <summary>经 <see cref="UIRoot.Pipeline"/> 找到元素的伪元素盒（<see cref="LayoutMapper.PaintOrder"/> 用）。</summary>
    internal static (GeneratedContentElement? Before, GeneratedContentElement? After) GeneratedOf(Element e) =>
        e.Root?.Pipeline is RenderPipeline p ? p.GetGenerated(e) : (null, null);

    // ------------------------------------------------------------ 样式

    /// <summary>
    /// 原始元素的样式重算之后：解析它的伪元素样式（只在样式表中可能有匹配规则时，见 <see cref="StyleInvalidation.MayGenerateContent"/>），
    /// 创建、更新或移除伪元素盒；输入框解析 <c>::placeholder</c> / <c>::selection</c>；登记查询容器。
    /// </summary>
    void UpdatePseudoElements(Element e, RenderBox box)
    {
        var style = box.Style;
        if (style is null) return;
        if (style.ContainerType != CssContainerType.Normal) _queryContainers.Add(e);
        // 经典滚动条的槽取决于 overflow / scrollbar-gutter / scrollbar-width（后两者不在布局分组里，单独检查）
        if ((_gutterBoxes.Count > 0 || EffectiveScrollbarStyle == ScrollbarStyle.Classic) && GutterStale(e, box))
        {
            box.LayoutStyleDirty = true;
            e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        }
        var inv = _invalidation;
        if (e is InputElement)
        {
            if (inv.UsesPlaceholder || inv.UsesSelection) UpdateInputPseudo(e, box, style);
            return;
        }
        // 列表项的 ::marker（RenderPipeline.Markers.cs）
        if (style.Display == CssDisplay.ListItem || _markers.Count > 0) UpdateMarker(e, box, style);
        // 块容器的 ::first-line / ::first-letter（开启行内格式化时，RenderPipeline.FirstLine.cs）
        if (_inlineFormatting && (inv.UsesFirstLine || inv.UsesFirstLetter || _inlinePseudo.Count > 0)) UpdateInlinePseudo(e, box, style);
        bool may = style.Display != CssDisplay.None && e is not ReplacedElement && inv.MayGenerateContent(e);
        if (!may && _generated.Count == 0) return;
        var view = box.GetView(this);
        if (!may && view.Before is null && view.After is null) return;
        UpdateGenerated(e, box, view, PseudoElementKind.Before, may);
        UpdateGenerated(e, box, view, PseudoElementKind.After, may);
    }

    void UpdateGenerated(Element e, RenderBox box, RenderBox view, PseudoElementKind kind, bool may)
    {
        var slot = kind == PseudoElementKind.Before ? view.Before : view.After;
        ComputedStyle? ps = null;
        string? text = null;
        CssAnimationState? state = null;
        AnimationEntry? entry = null;
        if (slot is not null) _cssAnimations.TryGetValue(slot, out entry);
        state = entry?.State;
        if (may)
        {
            try
            {
                if (!CssAnimationFeatures.IsEnabled)
                {
                    ps = _engine.Resolve(view, box.Style, kind, null);
                }
                else
                {
                    var animator = Animator;
                    var baseStyle = animator.ResolveBase(view, box.Style, kind);
                    bool generates = GeneratedText(baseStyle) is not null;
                    if ((state is not null || generates) && (state is not null || CssAnimator.HasAnimationDeclarations(baseStyle)))
                    {
                        _animationEventScratch.Clear();
                        ps = animator.Animate(view, baseStyle, box.Style, kind, slot?.Render?.Style, IsParentRendered(e), ref state, _animationTime,
                            _animationEventScratch);
                        QueueAnimationEvents(e);
                    }
                    else
                    {
                        ps = baseStyle;
                    }
                }
            }
            catch (InsufficientExecutionStackException)
            {
                ps = null;
            }
            if (ps is not null) text = GeneratedText(ps);
        }
        bool usesCounters = text is not null && UsesCounters(ps!.Content);
        if (text is null || ps is null)
        {
            if (slot is not null)
            {
                CancelGeneratedAnimation(slot, e);
                RemoveGenerated(e, slot);
                if (kind == PseudoElementKind.Before) view.Before = null;
                else view.After = null;
            }
            return;
        }
        var g = slot;
        if (g is null)
        {
            g = new GeneratedContentElement(e, kind);
            if (kind == PseudoElementKind.Before) view.Before = g;
            else view.After = g;
            _generated.Add(g);
            LayeringChanged();
        }
        if (state is null)
        {
            if (entry is not null) _cssAnimations.Remove(g);
        }
        else if (entry is null) _cssAnimations[g] = new AnimationEntry(state) { WakeAt = _animationTime };
        else
        {
            entry.State = state;
            entry.WakeAt = _animationTime;
        }
        g._root = e._root;
        var gb = RenderBox.Get(g);
        var old = gb.Style;
        // 用到计数器的文字由计数器阶段（样式阶段末尾）求出：这里只登记需要重算
        if (usesCounters || g.UsesCounters || HasCounterOps(ps) || (old is not null && HasCounterOps(old)))
        {
            if (old is null || usesCounters != g.UsesCounters || !Equals(old.Content, ps!.Content) || !SameCounterOps(old, ps)) _countersDirty = true;
        }
        g.UsesCounters = usesCounters;
        if (!usesCounters && !string.Equals(g.Text, text, StringComparison.Ordinal))
        {
            g.Text = text;
            g.LayoutDirty = true;
        }
        ApplyGeneratedStyle(g, old, ps);
    }

    /// <summary>应用伪元素的最终计算样式，并把差异转成原始元素上的布局 / 绘制失效（伪元素不走普通元素的脏标记遍历）。</summary>
    void ApplyGeneratedStyle(GeneratedContentElement g, ComputedStyle? old, ComputedStyle ps)
    {
        var gb = RenderBox.Get(g);
        if (!ReferenceEquals(old, ps))
        {
            gb.Style = ps;
            var diff = ComputedStyle.Diff(old, ps);
            if ((diff & (StyleDifference.Structure | StyleDifference.Layout)) != 0)
            {
                gb.LayoutStyleDirty = true;
                g.LayoutDirty = true;
            }
            else if ((diff & (StyleDifference.Paint | StyleDifference.Composite)) != 0 || (old is not null && DecorationChanged(old, ps)))
                g.PaintDirty = true;
            if (AffectsLayering(old, ps)) LayeringChanged();
        }
        if (!g.LayoutDirty && !g.PaintDirty) return;
        // 原始元素经布局阶段同步伪元素（容器：布局子节点；段落：重建段落）
        g.Originating.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        if (gb.HasBox)
        {
            DamageBox(gb);
            InvalidateCache(gb);
        }
    }

    /// <summary>伪元素不再生成（content/display 或原始元素隐藏）时取消其动画与过渡；事件派发给原始元素，事件的 pseudoElement 仍指示伪元素。</summary>
    void CancelGeneratedAnimation(GeneratedContentElement g, Element eventTarget)
    {
        if (!CssAnimationFeatures.IsEnabled) return;
        if (!_cssAnimations.TryGetValue(g, out var entry)) return;
        _animationEventScratch.Clear();
        Animator.Cancel(entry.State, _animationTime, _animationEventScratch);
        QueueAnimationEvents(eventTarget);
        _cssAnimations.Remove(g);
    }

    void RemoveGenerated(Element e, GeneratedContentElement g)
    {
        _generated.Remove(g);
        _cssAnimations.Remove(g);
        g.BackgroundImages?.Release();
        if (g.UsesCounters || HasCounterOps(g.Render?.Style)) _countersDirty = true;
        if (g.Render is { } gb)
        {
            if (gb.HasBox)
            {
                DamageBox(gb);
                InvalidateCache(gb);
            }
            gb.HasBox = false;
            gb.Geometry = default;
            gb.Layout?.Parent?.RemoveChild(gb.Layout);
        }
        g._root = null;
        LayeringChanged();
        e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    /// <summary>
    /// <c>content</c> 的文字；不生成盒（<c>normal</c>、<c>none</c>、<c>display: none</c>）时为 null。见 <see cref="ContentText"/>；
    /// 计数器在这里不产生文字（由计数器阶段按树序求值后替换，RenderPipeline.Counters.cs）。
    /// </summary>
    internal static string? GeneratedText(ComputedStyle ps)
    {
        if (ps.Display == CssDisplay.None) return null;
        if (ps.Content.Kind != CssContentKind.List) return null;
        return ContentText(ps.Content, ps, null);
    }

    /// <summary>
    /// 内容列表的文字：字符串与 <c>attr()</c>（计算值阶段已替换）原样连接；<c>open-quote / close-quote</c> 取 <c>quotes</c> 的第一对（auto 为弯引号）；
    /// <c>counter() / counters()</c> 经 <paramref name="counters"/> 求值（为 null 时不产生文字）；图像（不支持图像内容）不产生文字。
    /// </summary>
    internal static string ContentText(CssContent content, ComputedStyle ps, Func<CssContentItem, string>? counters)
    {
        var items = content.Items;
        if (items.Count == 1 && items[0].Kind == CssContentItemKind.String) return items[0].Text ?? "";
        var sb = new StringBuilder();
        foreach (var item in items)
        {
            switch (item.Kind)
            {
                case CssContentItemKind.String:
                    sb.Append(item.Text);
                    break;
                case CssContentItemKind.Counter:
                case CssContentItemKind.Counters:
                    if (counters is not null) sb.Append(counters(item));
                    break;
                case CssContentItemKind.OpenQuote:
                case CssContentItemKind.CloseQuote:
                {
                    bool open = item.Kind == CssContentItemKind.OpenQuote;
                    var q = ps.Quotes;
                    if (q.IsAuto) sb.Append(open ? '“' : '”');
                    else if (q.Strings.Count >= 2) sb.Append(q.Strings[open ? 0 : 1]);
                    break;
                }
            }
            // 生成内容的长度有上限（不可信的样式表不能让一个伪元素产生无界的段落）
            if (sb.Length > MaxGeneratedText) break;
        }
        return sb.Length > MaxGeneratedText ? sb.ToString(0, MaxGeneratedText) : sb.ToString();
    }

    /// <summary>内容列表中是否有 <c>counter() / counters()</c>。</summary>
    internal static bool UsesCounters(CssContent content)
    {
        if (content.Kind != CssContentKind.List) return false;
        var items = content.Items;
        for (int i = 0; i < items.Count; i++)
            if (items[i].Kind is CssContentItemKind.Counter or CssContentItemKind.Counters) return true;
        return false;
    }

    /// <summary>一个伪元素生成文字的长度上限（UTF-16 单元）。</summary>
    internal const int MaxGeneratedText = 4096;

    /// <summary>输入框的 <c>::placeholder</c> / <c>::selection</c>：变化时重建段落（占位文字的样式）或重绘（选区颜色）。</summary>
    void UpdateInputPseudo(Element e, RenderBox box, ComputedStyle style)
    {
        var view = box.GetView(this);
        var inv = _invalidation;
        var ph = inv.UsesPlaceholder ? ResolvePseudo(view, style, PseudoElementKind.Placeholder) : null;
        var sel = inv.UsesSelection ? ResolvePseudo(view, style, PseudoElementKind.Selection) : null;
        if (!ReferenceEquals(ph, view.PlaceholderStyle))
        {
            bool same = ph is not null && view.PlaceholderStyle is not null && ComputedStyle.Diff(view.PlaceholderStyle, ph) == StyleDifference.None;
            view.PlaceholderStyle = ph;
            if (!same) e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        }
        if (!ReferenceEquals(sel, view.SelectionStyle))
        {
            view.SelectionStyle = sel;
            e.MarkDirty(ElementDirtyFlags.Paint);
        }
    }

    ComputedStyle? ResolvePseudo(RenderBox view, ComputedStyle parent, PseudoElementKind kind)
    {
        try
        {
            return _engine.Resolve(view, parent, kind, null);
        }
        catch (InsufficientExecutionStackException)
        {
            return null;
        }
    }

    /// <summary>输入框占位文字的文本样式：有 <c>::placeholder</c> 规则时按其计算样式，否则沿用半透明的文字颜色。</summary>
    internal TextStyle PlaceholderTextStyle(Element input, ComputedStyle style) =>
        input.Render?.GetView(this).PlaceholderStyle is { } ph ? _textStyles.Get(ph) : _textStyles.Get(style, 0.5f);

    /// <summary>输入框选区的高亮色：<c>::selection</c> 的背景色（未指定或透明时为 null，用默认色）。</summary>
    internal Color? SelectionHighlight(Element input)
    {
        if (input.Render?.GetView(this).SelectionStyle is not { } sel) return null;
        var c = sel.ResolveColor(sel.BackgroundColor);
        return c.IsTransparent ? null : c;
    }

    /// <summary>输入框选区的文字色：<c>::selection</c> 的 <c>color</c>（未指定时沿用元素文字色，无需重绘）。</summary>
    internal Color? SelectionTextColor(Element input) =>
        input.Render?.GetView(this).SelectionStyle is { } sel ? sel.ResolveColor(sel.Color) : null;

    // ------------------------------------------------------------ 命中测试

    /// <summary>命中伪元素的盒时报告原始元素（伪元素不是事件目标，CSS Pseudo-Elements 4 §4）。</summary>
    static Element? MapGeneratedHit(Element? e)
    {
        if (e is GeneratedContentElement g) return g.Originating.IsAttached ? g.Originating : null;
        return e;
    }

    sealed class GeneratedAwareHitTester : HitTester
    {
        readonly RenderPipeline _p;

        public GeneratedAwareHitTester(RenderPipeline p) => _p = p;

        public override Element? HitTest(Point position) => MapGeneratedHit(_p.HitTestCore(position));
    }

    // ------------------------------------------------------------ 布局

    /// <summary>容器的伪元素盒：映射布局样式、按需重建段落（文字非空时是段落叶子，否则是没有子节点的容器）。</summary>
    int SyncGenerated(GeneratedContentElement? g, bool force)
    {
        if (g is null || g.Render is not { Style: not null } gb) return 0;
        bool created = false;
        if (gb.Layout is null)
        {
            gb.Layout = new LayoutNode { Owner = gb };
            created = true;
        }
        var node = gb.Layout;
        var kind = g.Text.Length > 0 ? BoxKind.Paragraph : BoxKind.Container;
        if (gb.Kind != kind)
        {
            gb.Kind = kind;
            gb.LayoutStyleDirty = true;
            created = true;
        }
        MapLayoutStyle(gb, node);
        int paragraphs = 0;
        if (kind == BoxKind.Paragraph)
        {
            bool layoutChange = created || force || g.LayoutDirty;
            if (gb.Paragraph is null || layoutChange || g.PaintDirty)
            {
                paragraphs++;
                var tl = BuildParagraph(gb, force ? null : gb.Paragraph?.Layout, out bool empty, out float maxFont);
                if (gb.Paragraph is null) gb.Paragraph = new TextParagraph(tl, empty);
                else
                {
                    gb.Paragraph.Layout = tl;
                    gb.Paragraph.IsEmpty = empty;
                }
                gb.Paragraph.MaxFontSize = maxFont;
                if (!ReferenceEquals(node.Measure, gb.Paragraph)) node.Measure = gb.Paragraph;
                if (layoutChange) node.MarkDirty();
            }
        }
        else
        {
            if (node.Measure is not null) node.Measure = null;
            gb.Paragraph = null;
            if (created || g.LayoutDirty) node.MarkDirty();
        }
        g.LayoutDirty = g.PaintDirty = false;
        return paragraphs;
    }

    /// <summary>段落中的伪元素文字（原始元素是段落或段落内的行内元素）：以伪元素的样式加进段落。</summary>
    /// <param name="depth">
    /// 开启行内格式化时（<see cref="_decorateInline"/>）行内的 <c>::before / ::after</c> 是行内盒（起止间距与装饰，第 2 期），
    /// 命中归属原始元素，这是原始元素在段落中的嵌套深度；为负时（列表标记等）只是样式片段。
    /// </param>
    void AddGeneratedInline(GeneratedContentElement? g, ParagraphBuilder builder, int depth = -1)
    {
        if (g is null || g.Render?.Style is not { } ps) return;
        // 列表标记的图像（list-style-image）：以占位代替文字。行内格式化的匿名段落（_seg）中它是段落开头的第 0 个占位，
        // 原子行内盒的占位排在它之后（EndSegment 按前导占位记录尺寸，TextParagraph 据此对应原子盒的序号）
        if (g.Kind == Css.Selectors.PseudoElementKind.Marker)
        {
            var mts = _textStyles.Get(ps, 1f, _inlineDecorations.Count > 0 ? _inlineDecorations.Peek() : _paragraphDecoration, _inlineShifts.Count > 0 ? _inlineShifts.Peek() : 0);
            builder.PushStyle(mts);
            bool image = TryAddMarkerImage(g, builder);
            builder.Pop();
            if (image)
            {
                if (ps.FontSize > _maxFontSize) _maxFontSize = ps.FontSize;
                g.LayoutDirty = g.PaintDirty = false;
                return;
            }
        }
        if (g.Text.Length == 0) return;
        // 伪元素的装饰叠加在原始元素（及其祖先）传播来的装饰上
        var outer = _inlineDecorations.Count > 0 ? _inlineDecorations.Peek() : _paragraphDecoration;
        float shift = _inlineShifts.Count > 0 ? _inlineShifts.Peek() : 0;
        var ts = _textStyles.Get(ps, 1f, outer, shift);
        int group = -1;
        // 首字母之前有带文字的伪元素：首字母不再适用（RenderPipeline.FirstLine.cs）
        if (_letterPending && g.Kind != Css.Selectors.PseudoElementKind.Marker && HasContent(g.Text)) NoteNonTextContent();
        if (_decorateInline && depth >= 0 && g.Kind is Css.Selectors.PseudoElementKind.Before or Css.Selectors.PseudoElementKind.After)
        {
            int deco = PushInlineBox(builder, g, g.Originating, ps, ts, depth, openStart: false);
            // 伪元素上的 opacity / filter / mix-blend-mode：成组绘制（第 3 期）
            if (IsInlineEffect(ps)) group = BeginInlineGroup(g, ps, builder.Length, deco);
        }
        else builder.PushStyle(ts);
        if (ps.FontSize > _maxFontSize) _maxFontSize = ps.FontSize;
        builder.AddText(g.Text);
        if (group >= 0) EndInlineGroup(group, builder.Length);
        builder.Pop();
        g.LayoutDirty = g.PaintDirty = false;
    }

    /// <summary>清理原始元素已离开树的伪元素。移除子树时已经按整个子树的旧墨迹计入损伤。</summary>
    void PruneGeneratedContent()
    {
        if (!_pruneGenerated) return;
        _pruneGenerated = false;
        PruneInlinePseudo();
        var stale = _generatedScratch;
        foreach (var g in _generated)
            if (!g.Originating.IsAttached || !ReferenceEquals(g.Originating.Root, _root)) stale.Add(g);
        foreach (var m in _markers)
            if (!m.Originating.IsAttached || !ReferenceEquals(m.Originating.Root, _root)) stale.Add(m);
        foreach (var g in stale)
        {
            _generated.Remove(g);
            _markers.Remove(g);
            _cssAnimations.Remove(g);
            g._root = null;
            g.BackgroundImages?.Release();
            g.ListImage?.Release();
            g.ListImage = null;
            if (g.Render is { } gb) gb.Layout?.Parent?.RemoveChild(gb.Layout);
            if (g.Originating.Render is { } ob && ob.GetView(this) is { } v)
            {
                if (ReferenceEquals(v.Before, g)) v.Before = null;
                if (ReferenceEquals(v.After, g)) v.After = null;
                if (ReferenceEquals(v.Marker, g)) v.Marker = null;
            }
        }
        stale.Clear();
    }

    // ------------------------------------------------------------ 文本属性的失效

    /// <summary>文本装饰（不继承，但传播到后代的文字）是否变化。</summary>
    static bool DecorationChanged(ComputedStyle a, ComputedStyle b) =>
        !ReferenceEquals(a.EffectsGroup, b.EffectsGroup)
        && (a.TextDecorationLine != b.TextDecorationLine || a.TextDecorationStyle != b.TextDecorationStyle
            || !a.TextDecorationColor.Equals(b.TextDecorationColor) || !a.TextDecorationThickness.Equals(b.TextDecorationThickness));

    /// <summary>
    /// 装饰线的使用颜色变化（<c>currentColor</c> 随 <c>color</c> 变化，计算值不变）：传播到的后代中自己设置了颜色的段落不会因继承而重建，
    /// 要单独标脏。只在开启行内格式化时检查（关闭时保持原有行为）。
    /// </summary>
    static bool DecorationColorChanged(ComputedStyle a, ComputedStyle b) =>
        a.TextDecorationLine != CssTextDecorationLine.None
        && !a.ResolveColor(a.TextDecorationColor).Equals(b.ResolveColor(b.TextDecorationColor));

    /// <summary>
    /// 元素是否开始 / 不再阻断外层装饰的传播（脱离常规流、原子行内盒，见 <see cref="DecorationInfo.Propagated"/>）：
    /// 后代段落的装饰随之变化。只在开启行内格式化时检查（关闭时保持原有行为）。
    /// </summary>
    static bool DecorationBarrierChanged(ComputedStyle a, ComputedStyle b) => BlocksDecoration(a) != BlocksDecoration(b);

    static bool BlocksDecoration(ComputedStyle s) =>
        s.Position is CssPosition.Absolute or CssPosition.Fixed
        || s.Display is CssDisplay.InlineBlock or CssDisplay.InlineFlex or CssDisplay.InlineGrid or CssDisplay.InlineTable;

    /// <summary>
    /// 元素的文本装饰变化：它传播到的后代段落（<c>text</c>、<c>span</c>、裸文本）要重建。不进入脱离常规流的后代（装饰不传播给它们）。
    /// </summary>
    static void MarkDecoratedText(Element e)
    {
        var stack = new Stack<Element>();
        stack.Push(e);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            // 行内格式化上下文的根（只在开启行内格式化时存在）：自身的行内 ::before / ::after 与 inside 标记也并入匿名段落，
            // 不在子节点中，标脏容器让它的匿名段落全部重建（内容不变时只换样式）
            if (x.Render?.Flow is not null) x.MarkDirty(ElementDirtyFlags.Layout);
            var ch = x.Children;
            for (int i = 0; i < ch.Count; i++)
            {
                var c = ch[i];
                if (c.IsTextNode)
                {
                    c.MarkDirty(ElementDirtyFlags.Paint);
                    continue;
                }
                if (c.Render?.Style is { } cs && cs.Position is CssPosition.Absolute or CssPosition.Fixed) continue;
                if (c.Render is { Kind: BoxKind.Paragraph or BoxKind.Inline } cb)
                {
                    c.MarkDirty(ElementDirtyFlags.Paint);
                    if (cb.Paragraph is { } p) p.LastBuiltStyle = null;
                }
                stack.Push(c);
            }
        }
    }

    /// <summary>继承的文本属性中影响断行与度量的部分是否变化（文本节点与父元素共享样式，需要单独判断）。</summary>
    static bool TextLayoutChanged(TextStyleGroup a, TextStyleGroup b) =>
        a.LetterSpacing != b.LetterSpacing || a.WordSpacing != b.WordSpacing || !a.TextIndent.Equals(b.TextIndent) || !a.TabSize.Equals(b.TabSize)
        || a.TextWrapMode != b.TextWrapMode || a.TextWrapStyle != b.TextWrapStyle || a.TextTransform != b.TextTransform || a.Hyphens != b.Hyphens;

    /// <summary>继承的文本属性中只影响绘制的部分（阴影、下划线位置、填充色）是否变化。</summary>
    static bool TextPaintChanged(TextStyleGroup a, TextStyleGroup b) =>
        !a.TextShadow.Equals(b.TextShadow) || !a.TextUnderlineOffset.Equals(b.TextUnderlineOffset)
        || a.TextUnderlinePosition != b.TextUnderlinePosition || !a.WebkitTextFillColor.Equals(b.WebkitTextFillColor);
}
