using System;
using System.Collections.Generic;
using AwAUI.Graphics;

namespace AwAUI.Svg;

/// <summary>SVG <c>font-style</c> 取值。</summary>
public enum SvgFontStyle : byte
{
    Normal,
    Italic,
    Oblique,
}

/// <summary>SVG <c>text-anchor</c> 水平对齐基准。</summary>
public enum SvgTextAnchor : byte
{
    Start,
    Middle,
    End,
}

/// <summary>SVG <c>dominant-baseline</c> 垂直基线对齐方式。</summary>
public enum SvgDominantBaseline : byte
{
    Auto,
    Alphabetic,
    Middle,
    Central,
    Hanging,
    TextTop,
    TextBottom,
    Mathematical,
}

/// <summary>SVG <c>text-decoration</c> 装饰线标志。</summary>
[Flags]
public enum SvgTextDecoration : byte
{
    None = 0,
    Underline = 1,
    LineThrough = 2,
    Overline = 4,
}

/// <summary>SVG <c>&lt;text&gt;</c> / <c>&lt;tspan&gt;</c> 中的一个已解析样式与坐标的文本片段。</summary>
public sealed class SvgTextSpan
{
    public SvgTextSpan(
        string text,
        float? x,
        float? y,
        float dx,
        float dy,
        string fontFamily,
        float fontSize,
        int fontWeight,
        SvgFontStyle fontStyle,
        SvgTextAnchor textAnchor,
        SvgDominantBaseline dominantBaseline,
        float letterSpacing,
        SvgTextDecoration decoration,
        Paint? fill,
        Paint? stroke,
        Stroke? strokeStyle,
        float opacity)
    {
        Text = text;
        X = x;
        Y = y;
        Dx = dx;
        Dy = dy;
        FontFamily = fontFamily;
        FontSize = fontSize;
        FontWeight = fontWeight;
        FontStyle = fontStyle;
        TextAnchor = textAnchor;
        DominantBaseline = dominantBaseline;
        LetterSpacing = letterSpacing;
        Decoration = decoration;
        Fill = fill;
        Stroke = stroke;
        StrokeStyle = strokeStyle;
        Opacity = opacity;
    }

    public string Text { get; }
    public float? X { get; }
    public float? Y { get; }
    public float Dx { get; }
    public float Dy { get; }
    public string FontFamily { get; }
    public float FontSize { get; }
    public int FontWeight { get; }
    public SvgFontStyle FontStyle { get; }
    public SvgTextAnchor TextAnchor { get; }
    public SvgDominantBaseline DominantBaseline { get; }
    public float LetterSpacing { get; }
    public SvgTextDecoration Decoration { get; }
    public Paint? Fill { get; }
    public Paint? Stroke { get; }
    public Stroke? StrokeStyle { get; }
    public float Opacity { get; }
}

/// <summary>一个完整的 SVG <c>&lt;text&gt;</c> 元素及其按文档顺序展平的片段列表。</summary>
public readonly struct SvgTextBlock
{
    public SvgTextBlock(float x, float y, IReadOnlyList<SvgTextSpan> spans)
    {
        X = x;
        Y = y;
        Spans = spans;
    }

    public float X { get; }
    public float Y { get; }
    public IReadOnlyList<SvgTextSpan> Spans { get; }
}

/// <summary>
/// SVG <c>&lt;text&gt;</c> / <c>&lt;tspan&gt;</c> 文本渲染扩展点（抽象类，design/11）。
/// <c>AwAUI.Svg</c> 不直接引用 <c>AwAUI.Text</c>，由上层（如 <c>AwAUI.UI.TextEngineSvgTextRenderer</c>）提供具体实现。
/// </summary>
public abstract class SvgTextRenderer
{
    /// <summary>在当前变换与裁剪状态下把 <paramref name="text"/> 绘制到 <paramref name="dc"/>。</summary>
    public abstract void DrawText(DrawingContext dc, in SvgTextBlock text);
}
