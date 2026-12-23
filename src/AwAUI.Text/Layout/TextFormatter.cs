using System;
using System.Collections.Generic;
using AwAUI.Graphics;

namespace AwAUI.Text;

/// <summary>
/// 行级排版（类似 WPF <c>TextFormatter</c>）：由调用方驱动断行，每次按给定宽度排出一行，各行宽度可以不同。
/// 用 <see cref="TextEngine.CreateFormatter"/>（单一样式）或 <see cref="ParagraphBuilder.BuildFormatter"/>（富文本）创建。
/// <para>
/// 分段、双向分析、字体回退与整形在创建时对全文做一次并缓存在本对象中，<see cref="FormatLine"/> 只做断行与行内排版。
/// 断行、重排、连字边界等与 <see cref="TextLayout"/> 是同一套代码：从 0 起以固定的有限宽度逐行排版，结果与
/// <see cref="TextLayout.Layout"/> 的各行相同（竖直坐标除外：<see cref="TextLine"/> 以自己的左上角为原点）。
/// </para>
/// <para>
/// 宽度不限时各行单独对齐（按自身宽度），而 <see cref="TextLayout"/> 按最宽一行对齐。不支持需要整段信息或改写整形结果的段落样式：
/// <see cref="ParagraphStyle.Ellipsis"/>、<see cref="TextAlign.Justify"/>、<see cref="ParagraphStyle.MaxLines"/>（行数由调用方控制）与
/// <see cref="TextWrapStyle.Balance"/>，创建时抛出 <see cref="NotSupportedException"/>。
/// </para>
/// <para>
/// 线程安全：本对象不是线程安全的，同一实例的调用须由调用方串行化（不同实例可在不同线程使用）。返回的 <see cref="TextLine"/>
/// 不可变且不依赖本对象的存续，可在任意线程并发读取（度量、绘制、命中测试）。字体集合变化后须重新创建格式化器。
/// </para>
/// </summary>
public sealed class TextFormatter
{
    // 只做过整形、从不布局也不对外暴露，所以它的整形结果不会被原地改写，各行可以直接共享
    readonly TextLayout _shaped;

    internal TextFormatter(TextLayout shaped) => _shaped = shaped;

    internal static void ThrowIfUnsupported(ParagraphStyle style)
    {
        string? name = !string.IsNullOrEmpty(style.Ellipsis) ? nameof(ParagraphStyle.Ellipsis)
            : style.TextAlign == TextAlign.Justify ? "TextAlign.Justify"
            : style.MaxLines > 0 ? nameof(ParagraphStyle.MaxLines)
            : style.TextWrapStyle == TextWrapStyle.Balance ? "TextWrapStyle.Balance"
            : null;
        if (name is not null) throw new NotSupportedException($"TextFormatter does not support ParagraphStyle {name}.");
    }

    /// <summary>全文。</summary>
    public string Text => _shaped.Text;

    public ParagraphStyle Style => _shaped.Style;

    /// <summary>
    /// 从 <paramref name="textPosition"/>（UTF-16 偏移）开始排一行。下一行从返回行的 <see cref="TextLine.EndOffset"/> 开始，
    /// 直到 <see cref="TextLine.IsLastLine"/>。每行至少前进一个字素簇（宽度再小也不会停滞）；空文本以及以强制换行结束的文本，
    /// 在文本末尾有一个空行。
    /// </summary>
    /// <param name="textPosition">行首：任一行的 <see cref="TextLine.EndOffset"/>，或任一不在连字内部的字素簇边界。</param>
    /// <param name="maxWidth">本行的可用宽度；取值规则与 <see cref="TextLayout.Layout"/> 相同。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="textPosition"/> 越界，或是没有空行的文本末尾。</exception>
    /// <exception cref="ArgumentException"><paramref name="textPosition"/> 在字素簇或连字内部。</exception>
    public TextLine FormatLine(int textPosition, float maxWidth)
    {
        int start = _shaped.LineStartUnit(textPosition);
        return new TextLine(_shaped.FormatLineView(start, TextLayout.NormalizeMaxWidth(maxWidth)));
    }
}

/// <summary>
/// <see cref="TextFormatter.FormatLine"/> 排出的一行（类似 WPF <c>TextLine</c>），不可变。
/// 坐标为逻辑像素，原点在本行的左上角（含对齐与缩进产生的水平偏移），竖直方向由调用方按 <see cref="LineMetrics.Height"/> 累加。
/// 文本偏移相对于全文。
/// </summary>
public sealed class TextLine
{
    readonly TextLayout _view;

    internal TextLine(TextLayout view)
    {
        _view = view;
        Metrics = view.GetLine(0);
    }

    /// <summary>度量：<see cref="LineMetrics.Index"/> 与 <see cref="LineMetrics.Top"/> 总是 0。</summary>
    public LineMetrics Metrics { get; }

    public int StartOffset => Metrics.StartOffset;

    /// <summary>行的结束偏移（含行尾空白与换行符），也是下一行的起始位置。</summary>
    public int EndOffset => Metrics.EndOffset;

    /// <summary>之后没有其他行。</summary>
    public bool IsLastLine => _view.IsFinalLineView;

    /// <summary>排版本行的可用宽度。</summary>
    public float MaxWidth => _view.MaxWidth;

    /// <summary>本行所在段落的基础方向是否为从右到左。</summary>
    public bool IsRightToLeft => _view.IsLineRightToLeft;

    /// <summary>把本行画到 <paramref name="origin"/>（行的左上角）。占位盒不绘制，见 <see cref="GetPlaceholderRect"/>。</summary>
    public void Paint(DrawingContext dc, Point origin, Paint? colorOverride = null) => _view.Paint(dc, origin, colorOverride);

    /// <summary>离水平位置 <paramref name="x"/> 最近的插入点（软换行的行尾为上游亲和性）。</summary>
    public TextPosition HitTest(float x) => _view.HitTestLine(0, x);

    /// <summary>
    /// 插入点的矩形（宽度为 0、高度为行高）。偏移须在 [<see cref="StartOffset"/>, <see cref="EndOffset"/>] 内；
    /// 两端的偏移按本行内的位置计算（软换行处该画在哪一行由调用方按亲和性决定）。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">偏移不在本行。</exception>
    public Rect GetCaretRect(TextPosition position)
    {
        if (position.Offset < StartOffset || position.Offset > EndOffset) throw new ArgumentOutOfRangeException(nameof(position));
        return _view.GetCaretRect(position);
    }

    /// <summary><paramref name="range"/> 落在本行内的部分的选区矩形（按视觉顺序合并，双向文本中可能有多个），追加到 <paramref name="result"/>。</summary>
    public void GetSelectionRects(TextRange range, IList<Rect> result) => _view.GetSelectionRects(range, result);

    /// <summary>第 <paramref name="index"/> 个占位盒（全文中的序号）在本行内的矩形；不在本行时为空矩形。</summary>
    public Rect GetPlaceholderRect(int index) => _view.GetPlaceholderRect(index);

    public override string ToString() => Metrics.ToString();
}
