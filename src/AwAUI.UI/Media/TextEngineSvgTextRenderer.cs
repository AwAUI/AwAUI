using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Svg;
using AwAUI.Text;

namespace AwAUI.UI;

/// <summary>
/// 基于 <see cref="TextEngine"/> 的 <see cref="SvgTextRenderer"/> 默认实现：使用 <see cref="ParagraphBuilder"/> 与
/// <see cref="TextLayout"/> 排版并绘制 SVG <c>&lt;text&gt;</c> / <c>&lt;tspan&gt;</c>，支持 <c>text-anchor</c>、
/// <c>dominant-baseline</c>、多行 <c>tspan</c>（<c>x</c> / <c>y</c> / <c>dx</c> / <c>dy</c>）、字体族/字重/斜体/字距与装饰线。
/// </summary>
public sealed class TextEngineSvgTextRenderer : SvgTextRenderer
{
    readonly TextEngine _textEngine;

    public TextEngineSvgTextRenderer(TextEngine textEngine)
    {
        _textEngine = textEngine ?? throw new ArgumentNullException(nameof(textEngine));
    }

    public override void DrawText(DrawingContext dc, in SvgTextBlock text)
    {
        if (dc is null || text.Spans.Count == 0) return;

        // 按 SVG 规范把片段分为定位块（chunk）：遇到显式 x 或 y 即开启新 chunk，同一 chunk 内共享 text-anchor 对齐
        float penX = text.X;
        float penY = text.Y;
        var spans = text.Spans;
        int i = 0;

        while (i < spans.Count)
        {
            var first = spans[i];
            if (first.X is { } ax) penX = ax;
            if (first.Y is { } ay) penY = ay;
            penX += first.Dx;
            penY += first.Dy;

            int chunkStart = i;
            i++;
            // 同 chunk 内允许追加不改变绝对 x/y 且无 dy 偏移的连续片段
            while (i < spans.Count && spans[i].X is null && spans[i].Y is null && spans[i].Dy == 0f && spans[i].Dx == 0f)
                i++;

            float advance = DrawChunk(dc, spans, chunkStart, i, penX, penY);
            penX += advance;
        }
    }

    float DrawChunk(DrawingContext dc, IReadOnlyList<SvgTextSpan> spans, int start, int end, float anchorX, float baselineY)
    {
        var head = spans[start];
        var baseStyle = ToTextStyle(head);
        var paraStyle = new ParagraphStyle
        {
            TextStyle = baseStyle,
            MaxLines = 1,
            WhiteSpace = WhiteSpace.Pre,
        };
        var builder = _textEngine.CreateParagraphBuilder(paraStyle);
        for (int idx = start; idx < end; idx++)
        {
            var span = spans[idx];
            var ts = idx == start ? baseStyle : ToTextStyle(span);
            builder.PushStyle(ts);
            builder.AddText(span.Text);
            builder.Pop();
        }

        var layout = builder.Build();
        layout.Layout(float.PositiveInfinity);

        float width = layout.Width;
        float height = layout.Height;
        float baseline = layout.LineCount > 0 ? layout.FirstBaseline : height * 0.8f;

        float drawX = head.TextAnchor switch
        {
            SvgTextAnchor.Middle => anchorX - width * 0.5f,
            SvgTextAnchor.End => anchorX - width,
            _ => anchorX,
        };

        float drawY = head.DominantBaseline switch
        {
            SvgDominantBaseline.Central or SvgDominantBaseline.Middle => baselineY - height * 0.5f,
            SvgDominantBaseline.Hanging or SvgDominantBaseline.TextTop => baselineY,
            SvgDominantBaseline.TextBottom => baselineY - height,
            SvgDominantBaseline.Mathematical => baselineY - baseline * 0.65f,
            _ => baselineY - baseline,
        };

        bool hasOpacity = head.Opacity < 1f;
        if (hasOpacity) dc.PushLayer(new LayerOptions(Math.Clamp(head.Opacity, 0f, 1f), BlendMode.SrcOver));
        layout.Paint(dc, new Point(drawX, drawY));
        if (hasOpacity) dc.PopLayer();

        return width;
    }

    static TextStyle ToTextStyle(SvgTextSpan span)
    {
        var families = ParseFamilies(span.FontFamily);
        var style = span.FontStyle switch
        {
            SvgFontStyle.Italic => FontStyle.Italic,
            SvgFontStyle.Oblique => FontStyle.Oblique,
            _ => FontStyle.Normal,
        };
        var decoration = TextDecorationLine.None;
        if ((span.Decoration & SvgTextDecoration.Underline) != 0) decoration |= TextDecorationLine.Underline;
        if ((span.Decoration & SvgTextDecoration.LineThrough) != 0) decoration |= TextDecorationLine.LineThrough;
        if ((span.Decoration & SvgTextDecoration.Overline) != 0) decoration |= TextDecorationLine.Overline;

        var brush = (span.Fill ?? span.Stroke)?.Brush ?? new SolidColorBrush(Color.Black);
        return new TextStyle
        {
            FontFamilies = families,
            FontSize = Math.Max(1f, span.FontSize),
            FontWeight = new FontWeight(Math.Clamp(span.FontWeight, 1, 1000)),
            FontStyle = style,
            Foreground = brush,
            LetterSpacing = span.LetterSpacing,
            Decoration = decoration,
        };
    }

    static string[] ParseFamilies(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new[] { "sans-serif" };
        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return new[] { "sans-serif" };
        for (int i = 0; i < parts.Length; i++)
            parts[i] = parts[i].Trim().Trim('\'', '"');
        return parts;
    }
}
