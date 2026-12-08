using AwAUI.Graphics;

namespace AwAUI.Svg.UnitTests;

/// <summary>&lt;marker&gt;（含 context-stroke / auto-start-reverse）与 &lt;text&gt; / &lt;tspan&gt; 扩展渲染测试。</summary>
public sealed class MarkerAndTextTests
{
    const string Ns = "xmlns=\"http://www.w3.org/2000/svg\"";

    sealed class RecordingTextRenderer : SvgTextRenderer
    {
        public List<SvgTextBlock> Blocks { get; } = new();

        public override void DrawText(DrawingContext dc, in SvgTextBlock text)
        {
            Blocks.Add(text);
            // 画一个标记矩形以验证 RenderText 被实际发出
            var paint = text.Spans[0].Fill ?? (Paint)Color.Black;
            dc.FillRect(new Rect(text.X, text.Y, 4, 4), paint);
        }
    }

    [Fact]
    public void Marker_end_and_context_stroke_render_arrow_at_line_endpoint()
    {
        var svg = $"""
            <svg {Ns} viewBox="0 0 40 20" width="40" height="20">
              <defs>
                <marker id="arrow" viewBox="0 0 10 10" refX="10" refY="5" markerWidth="8" markerHeight="8" orient="auto">
                  <path d="M 0 0 L 10 5 L 0 10 Z" fill="context-stroke"/>
                </marker>
              </defs>
              <line x1="2" y1="10" x2="34" y2="10" stroke="#e11d48" stroke-width="2" marker-end="url(#arrow)"/>
            </svg>
            """;
        var doc = SvgDocument.Parse(svg);
        Assert.Empty(doc.Diagnostics);

        using var bmp = SvgGolden.Render(doc, 40, 20, null, Color.Transparent);
        // 箭头尖端附近（x=28, y=10 及略偏 y=7 的翼部）应被 context-stroke 红色填充
        var tip = SvgGolden.Pixel(bmp, 30, 10);
        var wing = SvgGolden.Pixel(bmp, 22, 6);
        Assert.True(tip.R > 200 && tip.A > 200, $"Expected red arrow tip, got {tip}");
        Assert.True(wing.R > 200 && wing.A > 200, $"Expected red arrow wing, got {wing}");
    }

    [Fact]
    public void Marker_start_with_auto_start_reverse_and_marker_mid_render()
    {
        var svg = $"""
            <svg {Ns} viewBox="0 0 40 40" width="40" height="40">
              <defs>
                <marker id="tri" viewBox="0 0 10 10" refX="5" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse" markerUnits="userSpaceOnUse">
                  <rect x="0" y="0" width="10" height="10" fill="#2563eb"/>
                </marker>
                <marker id="dot" viewBox="0 0 10 10" refX="5" refY="5" markerWidth="6" markerHeight="6" markerUnits="userSpaceOnUse">
                  <circle cx="5" cy="5" r="5" fill="#16a34a"/>
                </marker>
              </defs>
              <polyline points="8,8 20,20 32,8" fill="none" stroke="#000" stroke-width="1"
                        marker-start="url(#tri)" marker-mid="url(#dot)" marker-end="url(#tri)"/>
            </svg>
            """;
        var doc = SvgDocument.Parse(svg);
        Assert.Empty(doc.Diagnostics);

        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        Assert.True(SvgGolden.Pixel(bmp, 8, 8).B > 200);
        Assert.True(SvgGolden.Pixel(bmp, 20, 20).G > 140);
        Assert.True(SvgGolden.Pixel(bmp, 32, 8).B > 200);
    }

    [Fact]
    public void Text_and_tspan_are_parsed_with_style_and_delegated_to_text_renderer()
    {
        var recorder = new RecordingTextRenderer();
        var svg = $"""
            <svg {Ns} viewBox="0 0 100 40" width="100" height="40">
              <text x="12" y="16" font-family="Inter, sans-serif" font-size="14" font-weight="bold"
                    font-style="italic" text-anchor="middle" dominant-baseline="central" fill="#0f172a">
                Hello <tspan x="12" dy="14" fill="#ef4444" text-decoration="underline">World</tspan>
              </text>
            </svg>
            """;
        var doc = SvgDocument.Parse(svg, new SvgParseOptions { TextRenderer = recorder });
        Assert.Empty(doc.Diagnostics);

        using var bmp = SvgGolden.Render(doc, 100, 40, null, Color.Transparent);
        Assert.Single(recorder.Blocks);
        var block = recorder.Blocks[0];
        Assert.Equal(12f, block.X);
        Assert.Equal(16f, block.Y);
        Assert.Equal(2, block.Spans.Count);

        var first = block.Spans[0];
        Assert.Equal("Hello ", first.Text);
        Assert.Equal("Inter, sans-serif", first.FontFamily);
        Assert.Equal(14f, first.FontSize);
        Assert.Equal(700, first.FontWeight);
        Assert.Equal(SvgFontStyle.Italic, first.FontStyle);
        Assert.Equal(SvgTextAnchor.Middle, first.TextAnchor);
        Assert.Equal(SvgDominantBaseline.Central, first.DominantBaseline);

        var second = block.Spans[1];
        Assert.Equal("World", second.Text);
        Assert.Equal(12f, second.X);
        Assert.Equal(14f, second.Dy);
        Assert.Equal(SvgTextDecoration.Underline, second.Decoration);
    }
}
