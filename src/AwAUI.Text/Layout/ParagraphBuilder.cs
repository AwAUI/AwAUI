using System;
using System.Collections.Generic;

namespace AwAUI.Text;

/// <summary>
/// 段落构建器：按样式栈追加文本与行内占位盒，最后 <see cref="Build"/> 得到 <see cref="TextLayout"/>（design/19「段落布局」）。
/// 不是线程安全的。<see cref="Build"/> 之后仍可继续追加并再次构建。
/// </summary>
public sealed class ParagraphBuilder
{
    /// <summary>占位盒在文本中占用的字符（U+FFFC OBJECT REPLACEMENT CHARACTER）。</summary>
    public const char PlaceholderChar = '\uFFFC';

    ParagraphStyle _style;
    readonly TextEngine _engine;
    TextLayout.PlainRepaint _repaint;
    readonly List<TextStyle> _stack = new();
    /// <summary>与 <see cref="_stack"/> 平行：该层对应的行内盒序号，普通样式为 -1。</summary>
    readonly List<int> _stackBoxes = new();
    readonly List<InlineBoxRun> _boxes = new();
    int _boxSeq;
    readonly List<StyleSpan> _spans = new();
    readonly List<PlaceholderRun> _placeholders = new();
    char[] _buffer = new char[64];
    string? _singleString;
    int _length;

    public ParagraphBuilder(ParagraphStyle style, TextEngine engine)
    {
        _style = style ?? throw new ArgumentNullException(nameof(style));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    /// <summary>
    /// 清空已追加的内容（文本、样式栈、行内盒与占位盒）并换上段落样式 <paramref name="style"/>，之后与新建的构建器相同，
    /// 但沿用内部缓冲：逐段构建大量段落的调用方（帧管线）可以只用一个构建器，不必每段分配构建器、文本缓冲与各个列表。
    /// 已经 <see cref="Build()"/> 出的布局不引用这些缓冲，不受影响。
    /// </summary>
    public void Reset(ParagraphStyle style)
    {
        _style = style ?? throw new ArgumentNullException(nameof(style));
        _stack.Clear();
        _stackBoxes.Clear();
        _boxes.Clear();
        _boxSeq = 0;
        _spans.Clear();
        _placeholders.Clear();
        _singleString = null;
        _length = 0;
        // 偶尔出现的超长段落不让缓冲长期占用内存
        if (_buffer.Length > MaxRetainedBuffer) _buffer = new char[64];
    }

    const int MaxRetainedBuffer = 4096;

    /// <summary>当前样式（栈顶；栈为空时为段落的默认文本样式）。</summary>
    public TextStyle CurrentStyle => _stack.Count > 0 ? _stack[_stack.Count - 1] : _style.TextStyle;

    /// <summary>已追加的 UTF-16 长度。</summary>
    public int Length => _length;

    /// <summary>已追加的占位盒数量。</summary>
    public int PlaceholderCount => _placeholders.Count;

    /// <summary>已压入的行内盒数量（<see cref="PushStyle(TextStyle, InlineBoxEdges)"/> 的次数）。</summary>
    public int InlineBoxCount => _boxes.Count;

    /// <summary>压入样式：之后追加的文本使用它，直到对应的 <see cref="Pop"/>。</summary>
    public void PushStyle(TextStyle style)
    {
        _stack.Add(style ?? throw new ArgumentNullException(nameof(style)));
        _stackBoxes.Add(-1);
    }

    /// <summary>
    /// 压入样式并开始一个行内盒（CSS 非原子行内元素），直到对应的 <see cref="Pop"/>。<paramref name="edges"/> 是它在行内方向的起止间距：
    /// 起始量加在盒内第一个可见字素簇之前、结束量加在最后一个之后，占据行内宽度并参与断行，但不产生断点（胶合在相邻字素簇上）；
    /// 盒被断行拆到多行时起始量只出现在第一次出现的行、结束量只出现在最后一次出现的行（<c>box-decoration-break: slice</c>）；
    /// 嵌套的盒在同一位置的间距叠加；没有文字的盒也按间距占位。
    /// </summary>
    /// <returns>行内盒的序号（从 0 起，按压入顺序），即 <see cref="TextLayout.GetInlineBoxFragments"/> 的参数。</returns>
    public int PushStyle(TextStyle style, InlineBoxEdges edges)
    {
        if (style is null) throw new ArgumentNullException(nameof(style));
        int parent = -1;
        for (int i = _stackBoxes.Count - 1; i >= 0 && parent < 0; i--) parent = _stackBoxes[i];
        int index = _boxes.Count;
        _boxes.Add(new InlineBoxRun(_length, -1, edges, style, parent, index, _boxSeq++, -1));
        _stack.Add(style);
        _stackBoxes.Add(index);
        return index;
    }

    /// <summary>
    /// 改写已压入的第 <paramref name="box"/> 个行内盒的起止间距（<see cref="PushStyle(TextStyle, InlineBoxEdges)"/> 的返回值；可以已经弹出）。
    /// 用于压入时还不知道某一侧是否真正结束的场合，例如 CSS 块中行内把行内盒拆到几个段落中时，到段尾仍未结束的盒去掉结束间距。
    /// </summary>
    public void SetInlineBoxEdges(int box, InlineBoxEdges edges)
    {
        if ((uint)box >= (uint)_boxes.Count) throw new ArgumentOutOfRangeException(nameof(box));
        _boxes[box] = _boxes[box].WithEdges(edges);
    }

    /// <summary>弹出最近压入的样式（及其行内盒）。栈为空时不做任何事。</summary>
    public void Pop()
    {
        if (_stack.Count == 0) return;
        int box = _stackBoxes[_stackBoxes.Count - 1];
        _stack.RemoveAt(_stack.Count - 1);
        _stackBoxes.RemoveAt(_stackBoxes.Count - 1);
        if (box >= 0) _boxes[box] = _boxes[box].Close(_length, _boxes.Count - 1, _boxSeq++);
    }

    public void AddText(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (text.Length == 0) return;
        if (_length == 0 && _singleString is null)
        {
            _singleString = text;
            _length = text.Length;
            RecordSpan(0, _length);
            return;
        }
        FlushSingleString();
        Append(text.AsSpan());
    }

    public void AddText(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return;
        FlushSingleString();
        Append(text);
    }

    /// <summary>追加一个行内占位盒（图片、行内组件）。它在文本中占一个 U+FFFC 字符，序号即 <see cref="TextLayout.GetPlaceholderRect"/> 的参数。</summary>
    public void AddPlaceholder(in PlaceholderStyle placeholder)
    {
        FlushSingleString();
        _placeholders.Add(new PlaceholderRun(_length, placeholder));
        Span<char> c = stackalloc char[1];
        c[0] = PlaceholderChar;
        Append(c);
    }

    void FlushSingleString()
    {
        if (_singleString is not { } s) return;
        _singleString = null;
        if (s.Length > _buffer.Length)
        {
            int cap = (int)Math.Min(int.MaxValue - 64, Math.Max((long)_buffer.Length * 2, s.Length));
            _buffer = new char[cap];
        }
        s.AsSpan().CopyTo(_buffer);
    }

    void Append(ReadOnlySpan<char> text)
    {
        if ((long)_length + text.Length > int.MaxValue - 64) throw new InvalidOperationException("Paragraph text is too long.");
        int start = _length;
        if (_length + text.Length > _buffer.Length)
        {
            int cap = (int)Math.Min(int.MaxValue - 64, Math.Max((long)_buffer.Length * 2, (long)_length + text.Length));
            Array.Resize(ref _buffer, cap);
        }
        text.CopyTo(_buffer.AsSpan(_length));
        _length += text.Length;
        RecordSpan(start, _length);
    }

    void RecordSpan(int start, int end)
    {
        var style = CurrentStyle;
        if (_spans.Count > 0 && ReferenceEquals(_spans[_spans.Count - 1].Style, style) && _spans[_spans.Count - 1].End == start)
            _spans[_spans.Count - 1] = new StyleSpan(_spans[_spans.Count - 1].Start, end, style);
        else
            _spans.Add(new StyleSpan(start, end, style));
    }

    /// <summary>完成构建：分段、双向分析、字体回退与整形在此完成；断行在 <see cref="TextLayout.Layout"/> 中进行。</summary>
    public TextLayout Build() => Build(null);

    /// <summary>
    /// 完成构建并返回逐行排版的 <see cref="TextFormatter"/>（分段与整形在此完成，之后构建器可继续使用，不影响返回的对象）。
    /// </summary>
    /// <exception cref="NotSupportedException">段落样式含格式化器不支持的项（见 <see cref="TextFormatter"/>）。</exception>
    public TextFormatter BuildFormatter()
    {
        TextFormatter.ThrowIfUnsupported(_style);
        return new TextFormatter(Build());
    }

    /// <summary>
    /// 完成构建。<paramref name="previous"/> 是同一段落上一次的布局：原文、占位盒位置、行内盒与片段边界都相同、样式只有绘制属性
    /// （颜色、前景、装饰、文字阴影）不同、占位盒只有尺寸与对齐不同时，复用它的整形结果，只换样式与占位尺寸
    /// （返回新实例，<paramref name="previous"/> 不变）。
    /// 字体集合发生变化（注册字体、回退变化）后不要传入旧布局：字体匹配结果不会重新计算。
    /// </summary>
    public TextLayout Build(TextLayout? previous) => Build(previous, out _);

    /// <summary>
    /// 供 UI 渲染管线在调用方独占旧 <see cref="TextLayout"/> 时原地复用内部缓冲（非共享、无行内附加状态时省去每帧对象与数组分配）；
    /// 不满足原地更新条件时等价于 <see cref="Build(TextLayout?)"/>。
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public TextLayout BuildOrUpdateInPlace(TextLayout? previous)
    {
        if (previous is not null && !previous.IsShared && _boxes.Count == 0 && _placeholders.Count == 0)
        {
            var span = _singleString is not null ? _singleString.AsSpan() : new ReadOnlySpan<char>(_buffer, 0, _length);
            if (_spans.Count == 1 && _spans[0].Start == 0 && _spans[0].End == span.Length
                && ReferenceEquals(_spans[0].Style, _style.TextStyle) && _repaint.TryApply(previous, _engine, _style, span))
                return previous;
            if (TextLayout.TryRecolor(previous, _engine, _style, span, _spans, _placeholders, Array.Empty<InlineBoxRun>()) is { } reused)
                return reused;
            if (_singleString is { Length: > 0 } single && previous.TryUpdateFastSingleAscii(_engine, _style, single, _spans))
                return previous;
            // 两种复用都不成立：等价于 Build(previous) 中重来失败的 TryRecolor 之后的完整构建
            return Build(null);
        }
        return Build(previous);
    }

    /// <summary>同 <see cref="Build(TextLayout?)"/>，并通过 <paramref name="recolored"/> 显式报告是否复用了 <paramref name="previous"/> 的整形结果。</summary>
    public TextLayout Build(TextLayout? previous, out bool recolored)
    {
        var boxes = SnapshotBoxes();
        var span = _singleString is not null ? _singleString.AsSpan() : new ReadOnlySpan<char>(_buffer, 0, _length);
        if (previous is not null
            && TextLayout.TryRecolor(previous, _engine, _style, span, _spans, _placeholders, boxes) is { } reused)
        {
            recolored = true;
            return reused;
        }
        recolored = false;
        var text = _singleString ?? (_length == 0 ? string.Empty : new string(_buffer, 0, _length));
        var spans = _spans.Count == 0
            || (_spans.Count == 1 && _spans[0].Start == 0 && _spans[0].End == _length && ReferenceEquals(_spans[0].Style, _style.TextStyle))
            ? Array.Empty<StyleSpan>()
            : _spans.ToArray();
        return new TextLayout(_engine, _style, text, spans, _placeholders.Count == 0 ? Array.Empty<PlaceholderRun>() : _placeholders.ToArray(), boxes);
    }

    /// <summary>行内盒的快照：尚未弹出的盒按从内到外的顺序在当前末尾结束（不改变构建器的状态，之后仍可继续追加）。</summary>
    InlineBoxRun[] SnapshotBoxes()
    {
        if (_boxes.Count == 0) return Array.Empty<InlineBoxRun>();
        var boxes = _boxes.ToArray();
        int seq = _boxSeq;
        for (int i = _stackBoxes.Count - 1; i >= 0; i--)
        {
            int b = _stackBoxes[i];
            if (b >= 0) boxes[b] = boxes[b].Close(_length, boxes.Length - 1, seq++);
        }
        return boxes;
    }
}

readonly struct StyleSpan
{
    public StyleSpan(int start, int end, TextStyle style)
    {
        Start = start;
        End = end;
        Style = style;
    }

    public int Start { get; }
    public int End { get; }
    public TextStyle Style { get; }
}

readonly struct PlaceholderRun
{
    public PlaceholderRun(int offset, PlaceholderStyle style)
    {
        Offset = offset;
        Style = style;
    }

    public int Offset { get; }
    public PlaceholderStyle Style { get; }
}
