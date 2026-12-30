using System;
using System.Collections.Generic;
using AwAUI.Graphics;

namespace AwAUI.Text;

// 只改变绘制属性时复用整形结果：悬停改文字颜色、选中态改前景、装饰或文字阴影变化时，原文、片段边界与影响布局的样式都没有变，
// 分段、双向分析、字体回退、整形与断行机会全部可以沿用，只需要换掉样式（颜色 / 画刷 / 装饰 / 阴影）并重新断行与生成绘制数据。
public sealed partial class TextLayout
{
    // 只供独占布局的 BuildOrUpdateInPlace 使用。整形和断行不变，不能写入线程内共享的样式表。
    internal struct PlainRepaint
    {
        // 构建器逐行复用。相同的样式切换只比较一次字体和段落度量；不保存布局或文字。
        ParagraphStyle? _from, _to;
        StyleInfo? _source;
        StyleInfo[]? _target;

        internal bool TryApply(TextLayout layout, TextEngine engine, ParagraphStyle style, ReadOnlySpan<char> text)
        {
            if (layout._isShared || layout._rich is not null || layout._styles.Length != 1
                || !ReferenceEquals(layout._styles[0], layout._strutStyle) || !ReferenceEquals(layout._engine, engine)
                || !text.SequenceEqual(layout.SourceSpan)) return false;
            if (ReferenceEquals(layout._style, style)) return true;
            if (!ReferenceEquals(_from, layout._style) || !ReferenceEquals(_to, style)
                || !ReferenceEquals(_source, layout._strutStyle))
            {
                if (!ParagraphEquivalent(layout._style, style)) return false;
                var (info, styles) = layout.SharedStyles(style.TextStyle);
                if (!ReferenceEquals(info.Primary, layout._strutStyle.Primary)) return false;
                _from = layout._style;
                _to = style;
                _source = layout._strutStyle;
                _target = styles;
            }
            layout._style = style;
            layout._styles = _target!;
            layout._strutStyle = layout._styles[0];
            layout._paintData = null;
            if (layout._layoutExtras is { } ex)
            {
                ex.SegmentPaintData = null;
                ex.RangeMaskData = null;
            }
            return true;
        }
    }

    /// <summary>
    /// 与 <paramref name="previous"/> 相比只有绘制属性不同时，返回共享其整形结果的新布局；否则返回 null（调用方完整构建）。
    /// 条件：同一引擎、相同原文、占位盒位置相同、行内盒（范围、间距、嵌套）相同、片段边界相同且每个片段的样式在布局上等价
    /// （<see cref="LayoutEquivalent"/>），段落样式除文本样式的绘制属性外完全相同。占位盒的尺寸与对齐不参与整形：只有它们变化时
    /// 同样复用整形结果（等同于再调用 <see cref="WithPlaceholderSizes"/>）。
    /// </summary>
    internal static TextLayout? TryRecolor(TextLayout previous, TextEngine engine, ParagraphStyle style, ReadOnlySpan<char> text,
        List<StyleSpan> spans, List<PlaceholderRun> placeholders, InlineBoxRun[] boxes)
    {
        if (!ReferenceEquals(previous._engine, engine)) return null;
        if (!text.SequenceEqual(previous.SourceSpan)) return null;
        if (!ParagraphEquivalent(previous._style, style)) return null;
        int prevSpanCount = previous._spanList.Length == 0 && previous._sourceLength > 0 ? 1 : previous._spanList.Length;
        if (placeholders.Count != previous._placeholders.Length || spans.Count != prevSpanCount) return null;
        if (boxes.Length != previous._boxes.Length) return null;
        bool placeholdersChanged = false;
        for (int i = 0; i < placeholders.Count; i++)
        {
            var a = previous._placeholders[i];
            var b = placeholders[i];
            if (a.Offset != b.Offset) return null;
            placeholdersChanged |= !SamePlaceholder(a.Style, b.Style);
        }
        for (int i = 0; i < boxes.Length; i++)
            if (!previous._boxes[i].SameLayout(boxes[i])) return null;

        var strut = ReferenceEquals(style.TextStyle, previous._style.TextStyle)
            ? previous._strutStyle
            : previous.RecolorInfo(previous._strutStyle, style.TextStyle);
        var styles = new StyleInfo[previous._styles.Length];
        for (int i = 0; i < spans.Count; i++)
        {
            var oldSpan = previous._spanList.Length == 0
                ? new StyleSpan(0, previous._sourceLength, previous._style.TextStyle)
                : previous._spanList[i];
            var newSpan = spans[i];
            if (oldSpan.Start != newSpan.Start || oldSpan.End != newSpan.End || !LayoutEquivalent(oldSpan.Style, newSpan.Style)) return null;
            int k = previous.StyleIndexOf(oldSpan.Style);
            if (k < 0) return null;
            if (styles[k] is null)
                styles[k] = ReferenceEquals(newSpan.Style, style.TextStyle) ? strut : previous.RecolorInfo(previous._styles[k], newSpan.Style);
            else if (!ReferenceEquals(styles[k].Style, newSpan.Style))
                return null;   // 原来共用一个样式的片段现在各不相同：样式下标的对应关系变了，完整构建
        }
        for (int k = 0; k < styles.Length; k++)
            styles[k] ??= ReferenceEquals(previous._styles[k], previous._strutStyle) ? strut : previous._styles[k];
        var nextSpans = spans.Count == 0
            || (spans.Count == 1 && spans[0].Start == 0 && spans[0].End == text.Length && ReferenceEquals(spans[0].Style, style.TextStyle))
            ? Array.Empty<StyleSpan>()
            : spans.ToArray();
        var recolored = new TextLayout(previous, style, nextSpans, styles, strut, boxes);
        return placeholdersChanged ? new TextLayout(recolored, placeholders.ToArray()) : recolored;
    }

    /// <summary>复制构造：共享整形与分段结果（全部不可变），换上新的样式；断行与绘制数据在新实例上重新计算。</summary>
    TextLayout(TextLayout source, ParagraphStyle style, StyleSpan[] spans, StyleInfo[] styles, StyleInfo strut, InlineBoxRun[] boxes)
    {
        source._isShared = true;
        _isShared = true;
        _engine = source._engine;
        _style = style;
        _source = source._source;
        _sourceLength = source._sourceLength;
        _fastTextChars = source._fastTextChars;
        _text = source._text;
        _shapeText = source._shapeText;
        _levels = source._levels;
        _singleParaLevel = source._singleParaLevel;
        _styles = styles;
        _strutStyle = strut;
        _strutAbove = source._strutAbove;
        _strutBelow = source._strutBelow;
        _strutXHeight = source._strutXHeight;
        _items = source._items;
        _pieces = source.PristinePieces;
        _directGlyphs = source._directGlyphs;
        _units = source.PristineUnits;
        _unitCount = source._unitCount;
        _unitOfChar = source._unitOfChar;
        _segments = source._segments;
        _segmentCount = source._segmentCount;
        // 富文本状态：与 source 的 spans / boxes 引用相同时直接共享 RichData（零分配）
        if (ReferenceEquals(spans, source._spanList) && ReferenceEquals(boxes, source._boxes))
        {
            _rich = source._rich;
        }
        else if (source._rich is { } sr)
        {
            var r = sr.Clone();
            r.Spans = spans;
            r.Boxes = boxes;
            _rich = r;
        }
        else if (spans.Length > 0 || boxes.Length > 0)
        {
            _rich = new RichData { Spans = spans, Boxes = boxes };
        }
        // 只取决于整形结果的惰性数据
        if (source._layoutExtras is { } sex && (sex.Prefix is not null || sex.GlyphPrefix is not null))
        {
            var ex = Extras;
            ex.Prefix = sex.Prefix;
            ex.GlyphPrefix = sex.GlyphPrefix;
        }
        _minIntrinsic = source._minIntrinsic;
        _maxIntrinsic = source._maxIntrinsic;
    }

    int StyleIndexOf(TextStyle style)
    {
        for (int i = 0; i < _styles.Length; i++)
            if (ReferenceEquals(_styles[i].Style, style)) return i;
        return -1;
    }

    /// <summary>沿用 <paramref name="old"/> 的字体、字号、间距与特性，只换样式引用与画笔。</summary>
    StyleInfo RecolorInfo(StyleInfo old, TextStyle s) => new()
    {
        Style = s,
        Query = old.Query,
        Primary = old.Primary,
        PrimaryVariation = old.PrimaryVariation,
        Paint = s.Foreground is { } brush ? new Paint(brush) : new Paint(s.Color),
        Size = old.Size,
        LetterSpacing = old.LetterSpacing,
        WordSpacing = old.WordSpacing,
        LineHeight = old.LineHeight,
        Features = old.Features,
    };

    /// <summary>
    /// 两个文本样式在布局上是否等价：除颜色、前景画刷、装饰（线、颜色、样式、粗细、位置）与文字阴影之外的属性全部相同。
    /// 这些绘制属性只在生成绘制数据时读取，不参与分段、整形与断行。
    /// </summary>
    internal static bool LayoutEquivalent(TextStyle a, TextStyle b)
    {
        if (ReferenceEquals(a, b)) return true;
        return a.FontSize.Equals(b.FontSize) && a.FontWeight == b.FontWeight && a.FontStyle == b.FontStyle && a.FontStretch == b.FontStretch
            && a.BaselineShift.Equals(b.BaselineShift) && a.LetterSpacing.Equals(b.LetterSpacing) && a.WordSpacing.Equals(b.WordSpacing)
            && Nullable.Equals(a.LineHeight, b.LineHeight) && a.TextTransform == b.TextTransform
            && string.Equals(a.Locale, b.Locale, StringComparison.Ordinal) && a.Variation.Equals(b.Variation)
            && SameFamilies(a.FontFamilies, b.FontFamilies) && SameFeatures(a.Features, b.Features);
    }

    static bool ParagraphEquivalent(ParagraphStyle a, ParagraphStyle b)
    {
        if (ReferenceEquals(a, b)) return true;
        return LayoutEquivalent(a.TextStyle, b.TextStyle) && a.TextAlign == b.TextAlign && a.Direction == b.Direction && a.MaxLines == b.MaxLines
            && string.Equals(a.Ellipsis, b.Ellipsis, StringComparison.Ordinal) && a.LineHeight.Equals(b.LineHeight) && a.LineBreak == b.LineBreak
            && a.WhiteSpace == b.WhiteSpace && a.WordBreak == b.WordBreak && a.OverflowWrap == b.OverflowWrap
            && a.TextIndent.Equals(b.TextIndent) && a.TextIndentPercent.Equals(b.TextIndentPercent) && a.HangingIndent == b.HangingIndent
            && a.IndentEachLine == b.IndentEachLine && a.TabSize.Equals(b.TabSize) && a.TabSizeIsLength == b.TabSizeIsLength
            && a.TextWrapStyle == b.TextWrapStyle;
    }

    static bool SamePlaceholder(in PlaceholderStyle a, in PlaceholderStyle b) =>
        a.Width.Equals(b.Width) && a.Height.Equals(b.Height) && a.Alignment == b.Alignment && a.Baseline.Equals(b.Baseline)
        && a.BaselineShift.Equals(b.BaselineShift);

    static bool SameFamilies(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
        return true;
    }

    static bool SameFeatures(IReadOnlyList<FontFeature>? a, IReadOnlyList<FontFeature>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        int na = a?.Count ?? 0, nb = b?.Count ?? 0;
        if (na != nb) return false;
        for (int i = 0; i < na; i++)
        {
            var x = a![i];
            var y = b![i];
            if (x.Tag != y.Tag || x.Value != y.Value || x.Start != y.Start || x.End != y.End) return false;
        }
        return true;
    }
}
