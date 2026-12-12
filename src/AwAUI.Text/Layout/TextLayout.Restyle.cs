using System;
using System.Collections.Generic;

namespace AwAUI.Text;

// 按文本前缀换样式（CSS ::first-line，design/27 P3）：首行的文字使用首行样式，首行的断点又取决于首行样式下的度量。
// 调用方先用「全部文字都换成首行样式」的布局求出第一行的终点（浏览器按首行样式排第一行，第一行在哪里断开只取决于第一行内的内容），
// 再用本方法只把这一段前缀换成首行样式，得到最终的布局。
public sealed partial class TextLayout
{
    /// <summary>
    /// 返回把 [0, <paramref name="end"/>) 内文字的样式按 <paramref name="map"/> 替换后的新布局（重新分段与整形，本对象不变）：
    /// 样式片段在 <paramref name="end"/> 处切开；占位盒（含尺寸）与行内盒（含间距与样式）不变。<paramref name="end"/> 不小于原文长度时
    /// 全部文字都换样式。<paramref name="previous"/> 是同一段落上一次的结果：与之相比只有绘制属性不同时复用它的整形结果
    /// （与 <see cref="ParagraphBuilder.Build(TextLayout?)"/> 的复用条件相同）。<paramref name="map"/> 对同一输入应返回同一实例（相同的
    /// 样式实例才共用一个样式项）。
    /// </summary>
    public TextLayout WithPrefixStyles(int end, Func<TextStyle, TextStyle> map, TextLayout? previous = null)
    {
        if (map is null) throw new ArgumentNullException(nameof(map));
        int n = _sourceLength;
        if (end > n) end = n;
        if (end <= 0) return this;
        var spans = new List<StyleSpan>(_spanList.Length + 2);
        int covered = 0;
        var defaultStyle = _style.TextStyle;
        foreach (var span in _spanList)
        {
            // 不在任何片段中的文字使用段落的默认样式（构建器总是为追加的文字记录片段，这里只是防御）
            if (span.Start > covered) AddMapped(spans, covered, span.Start, defaultStyle, end, map);
            AddMapped(spans, span.Start, span.End, span.Style, end, map);
            covered = Math.Max(covered, span.End);
        }
        if (covered < n) AddMapped(spans, covered, n, defaultStyle, end, map);
        var placeholders = _placeholders;
        if (previous is not null)
        {
            var list = new List<PlaceholderRun>(placeholders);
            if (TryRecolor(previous, _engine, _style, SourceSpan, spans, list, _boxes) is { } recolored) return recolored;
        }
        return new TextLayout(_engine, _style, SourceString, spans.ToArray(), placeholders, _boxes);
    }

    /// <summary>
    /// 原文的前 <paramref name="length"/> 个 UTF-16 单元（不切开代理对）组成的新布局，全部文字的样式按 <paramref name="map"/> 替换：用于探测
    /// 首行样式下第一行的断点而不必整形整段（长段落）。超出前缀的占位盒被丢弃，跨越终点的行内盒在终点处截断（没有结束间距），
    /// 之后才开始的行内盒成为终点处的空盒（没有间距）。<paramref name="length"/> 不小于原文长度时等同于
    /// <see cref="WithPrefixStyles"/>(<see cref="int.MaxValue"/>, map)。
    /// </summary>
    public TextLayout PrefixWithStyles(int length, Func<TextStyle, TextStyle> map)
    {
        if (map is null) throw new ArgumentNullException(nameof(map));
        int n = _sourceLength;
        if (length >= n) return WithPrefixStyles(int.MaxValue, map);
        if (length < 0) length = 0;
        if (length > 0 && char.IsHighSurrogate(SourceSpan[length - 1])) length--;
        var spans = new List<StyleSpan>(_spanList.Length);
        int covered = 0;
        var defaultStyle = _style.TextStyle;
        foreach (var span in _spanList)
        {
            if (span.Start >= length) break;
            if (span.Start > covered) spans.Add(new StyleSpan(covered, span.Start, map(defaultStyle)));
            spans.Add(new StyleSpan(span.Start, Math.Min(span.End, length), map(span.Style)));
            covered = Math.Max(covered, Math.Min(span.End, length));
        }
        if (covered < length) spans.Add(new StyleSpan(covered, length, map(defaultStyle)));
        int count = 0;
        while (count < _placeholders.Length && _placeholders[count].Offset < length) count++;
        var placeholders = new PlaceholderRun[count];
        Array.Copy(_placeholders, placeholders, count);
        var boxes = _boxes.Length == 0 ? _boxes : new InlineBoxRun[_boxes.Length];
        for (int i = 0; i < boxes.Length; i++)
        {
            var b = _boxes[i];
            if (b.End <= length) boxes[i] = b;
            else if (b.Start < length) boxes[i] = new InlineBoxRun(b.Start, length, new InlineBoxEdges(b.Edges.Start, 0), b.Style, b.Parent, b.SubtreeEnd, b.StartSeq, b.EndSeq);
            else boxes[i] = new InlineBoxRun(length, length, InlineBoxEdges.None, b.Style, b.Parent, b.SubtreeEnd, b.StartSeq, b.EndSeq);
        }
        return new TextLayout(_engine, _style, SourceString.Substring(0, length), spans.ToArray(), placeholders, boxes);
    }

    static void AddMapped(List<StyleSpan> spans, int start, int stop, TextStyle style, int end, Func<TextStyle, TextStyle> map)
    {
        if (stop <= start) return;
        if (stop <= end) spans.Add(new StyleSpan(start, stop, map(style)));
        else if (start >= end) spans.Add(new StyleSpan(start, stop, style));
        else
        {
            spans.Add(new StyleSpan(start, end, map(style)));
            spans.Add(new StyleSpan(end, stop, style));
        }
    }
}
