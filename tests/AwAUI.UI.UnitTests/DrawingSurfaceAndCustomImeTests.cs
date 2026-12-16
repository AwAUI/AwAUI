using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Svg;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>Wave 0 底座验证：DrawingSurface 约束测量与局部重绘、自定义 ITextInputClient IME 桥、TextEngineSvgTextRenderer。</summary>
public sealed class DrawingSurfaceAndCustomImeTests
{
    sealed class FakeCustomTextClient : ITextInputClient
    {
        public string Text = "";
        public string CompositionText = "";
        public int SelectionStart;
        public int SelectionEnd;
        public Rect CaretRect = new(10, 20, 2, 16);
        public List<string> Events = new();

        public TextInputOptions Options => new(TextInputContentType.Text, multiline: true, autoCorrect: false);
        public int Length => Text.Length + CompositionText.Length;
        public TextInputRange Selection
        {
            get => new(SelectionStart, SelectionEnd);
            set { SelectionStart = value.Start; SelectionEnd = value.End; }
        }
        public TextInputRange? Composition => CompositionText.Length > 0 ? new TextInputRange(SelectionStart, SelectionStart + CompositionText.Length) : null;
        public string GetText(TextInputRange range) => (Text + CompositionText).Substring(Math.Min(range.Start, Length), Math.Max(0, Math.Min(range.End, Length) - Math.Min(range.Start, Length)));
        public Rect GetCaretRect() => CaretRect;
        public Rect GetTextBounds(TextInputRange range) => CaretRect;

        public void SetComposition(string text, TextInputRange selection)
        {
            CompositionText = text;
            Events.Add("comp:" + text);
        }

        public void Commit(string text)
        {
            CompositionText = "";
            Text += text;
            SelectionStart = SelectionEnd = Text.Length;
            Events.Add("commit:" + text);
        }

        public void ReplaceRange(TextInputRange range, string text)
        {
            Events.Add($"replace:{range.Start}-{range.End}:{text}");
        }
    }

    [Fact]
    public void DrawingSurface_measures_from_available_width_and_supports_selective_paint_version_caching()
    {
        int paintCount = 0;
        var paintVer = new State<int>(0);
        var unrelated = new State<int>(0);
        var surfaceRef = new Ref<Element>();

        Action<DrawingSurfacePaintContext> draw = ctx =>
        {
            paintCount++;
            var color = paintVer.Value == 0 ? Color.FromRgb(255, 0, 0) : Color.FromRgb(0, 0, 255);
            ctx.DrawingContext.FillRect(ctx.ContentBox, color);
        };
        Func<DrawingSurfaceMeasureContext, Size> measure = ctx =>
        {
            float w = float.IsFinite(ctx.AvailableWidth) ? ctx.AvailableWidth : 100f;
            return new Size(w, w * 0.5f);
        };

        var h = new PipelineHarness(new Lambda
        {
            Render = () =>
            {
                _ = unrelated.Value;
                return new Div
                {
                    Style = "width: 120px; display: flex; flex-direction: column;",
                    Children =
                    {
                        new DrawingSurface
                        {
                            Id = "surf",
                            Ref = surfaceRef,
                            Measure = measure,
                            Draw = draw,
                            PaintVersion = paintVer.Value,
                        },
                    },
                };
            },
        });

        Assert.Equal(new Size(120, 60), h.Box("surf").Size);
        using (var bmp = h.Render())
            Assert.True(bmp.GetPixel(10, 10).R > 0.9f);
        Assert.Equal(1, paintCount);

        // 无关状态导致重建，但 PaintVersion 与委托不变 → 不重录
        unrelated.Value = 1;
        h.Frame();
        using (var _ = h.Render()) { }
        Assert.Equal(1, paintCount);

        // 命令式 InvalidatePaint 直接重绘该图层
        paintVer.Value = 1;
        ((DrawingSurfaceElement)surfaceRef.Current!).InvalidatePaint();
        h.Frame();
        using (var bmp2 = h.Render())
            Assert.True(bmp2.GetPixel(10, 10).B > 0.9f);
        Assert.Equal(2, paintCount);
    }

    [Fact]
    public void Surface_tiles_update_only_intersections_and_preserve_other_pixels()
    {
        var reference = new Ref<Element>();
        var cells = new List<Rect>();
        var color = Color.Black;
        var h = new PipelineHarness(new DrawingSurface
        {
            Ref = reference, TileSize = 32, Style = "width: 80px; height: 64px;",
            DrawTile = (context, tile) =>
            {
                cells.Add(tile);
                context.DrawingContext.FillRect(context.ContentBox, color);
            },
        });
        Assert.Equal(6, cells.Count);
        var e = Assert.IsType<DrawingSurfaceElement>(reference.Current);
        cells.Clear();
        color = Color.White;
        e.InvalidatePaint(new Rect(32, 0, 32, 32));
        h.Frame();
        Assert.Equal(new Rect(32, 0, 32, 32), Assert.Single(cells));
        using (var image = h.Render())
        {
            Assert.Equal(Color.Black, image.GetPixel(31, 2));
            Assert.Equal(Color.White, image.GetPixel(32, 2));
            Assert.Equal(Color.Black, image.GetPixel(64, 2));
        }
        cells.Clear();
        e.InvalidatePaint(new Rect(63, 31, 4, 4));
        e.InvalidatePaint(new Rect(0, 0, 5, 5));
        h.Frame();
        Assert.Equal(5, cells.Count);
        cells.Clear();
        e.InvalidatePaint(new Rect(80, 20, 1, 2));
        h.Frame();
        Assert.Empty(cells);
        e.InvalidatePaint();
        h.Frame();
        Assert.Equal(6, cells.Count);
    }

    [Fact]
    public void Repainting_a_surface_only_notifies_when_its_size_changes()
    {
        var surface = new Ref<Element>();
        var widths = new List<float>();
        var width = new State<int>(70);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new DrawingSurface
            {
                Ref = surface,
                Style = $"width: {width.Value}px; height: 32px;",
                OnContentBoxChanged = (box, _) => widths.Add(box.Width),
            },
        });
        using (h.Render()) { }
        h.Frame();
        Assert.Equal(new[] { 70f }, widths);
        ((DrawingSurfaceElement)surface.Current!).InvalidatePaint();
        h.Frame();
        using (h.Render()) { }
        h.Frame();
        Assert.Single(widths);
        width.Value = 110;
        h.Frame();
        using (h.Render()) { }
        h.Frame();
        Assert.Equal(new[] { 70f, 110f }, widths);
    }

    [Fact]
    public void Custom_element_with_TextInputClient_attaches_to_platform_IME_and_receives_composition_and_commit()
    {
        var client = new FakeCustomTextClient();
        var fixture = new TextInputFixture(_ => new Div
        {
            Children =
            {
                new DrawingSurface
                {
                    Id = "editor",
                    TabIndex = 0,
                    Width = 200,
                    Height = 100,
                    TextInputClient = client,
                },
                new Button { Id = "other", Children = { "btn" } },
            },
        });

        fixture.Focus("editor");
        Assert.Same(client, fixture.Ime.Client);
        Assert.Same(fixture.Host.Root.RootElement.ById("editor"), fixture.Host.Root.Input.ActiveTextInputElement);

        fixture.Ime.Compose("ni", 2);
        fixture.Ime.CommitComposition("你");
        Assert.Equal(new[] { "comp:ni", "commit:你" }, client.Events);
        Assert.Equal("你", client.Text);

        // 光标移动后通知 IME，AfterFrame 将新矩形同步到平台
        client.CaretRect = new Rect(42, 64, 2, 16);
        fixture.Host.Root.RootElement.ById("editor").NotifyTextInputStateChanged();
        fixture.Frame();
        Assert.Equal(new Rect(42, 64, 2, 16), fixture.Ime.LastCaretRect);

        // 移动焦点到按钮时解绑自定义 IME 客户端
        fixture.Focus("other");
        Assert.Null(fixture.Ime.Client);
    }

    [Fact]
    public void TextEngineSvgTextRenderer_renders_mermaid_like_svg_with_markers_and_text()
    {
        var te = new TestTextEngine();
        var svg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 40" width="120" height="40">
              <defs>
                <marker id="arr" viewBox="0 0 10 10" refX="10" refY="5" markerWidth="6" markerHeight="6" orient="auto">
                  <path d="M 0 0 L 10 5 L 0 10 Z" fill="context-stroke"/>
                </marker>
              </defs>
              <rect x="4" y="8" width="44" height="24" rx="4" fill="#e2e8f0" stroke="#334155"/>
              <text x="26" y="20" font-size="10" text-anchor="middle" dominant-baseline="central" fill="#0f172a">Node A</text>
              <line x1="48" y1="20" x2="104" y2="20" stroke="#334155" stroke-width="2" marker-end="url(#arr)"/>
            </svg>
            """;
        var doc = SvgDocument.Parse(svg, new SvgParseOptions { TextRenderer = new TextEngineSvgTextRenderer(te) });
        Assert.Empty(doc.Diagnostics);

        var dl = doc.ToDisplayList(new Rect(0, 0, 120, 40));
        using var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(120, 40), scale: 1);
        target.Render(dl, new RenderOptions(Color.White));

        // 验证节点底色、箭头都有非白像素
        Assert.NotEqual(Color.White, target.Bitmap.GetPixel(10, 12));
        Assert.NotEqual(Color.White, target.Bitmap.GetPixel(100, 20));
    }
}
