using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 行内格式化开启时（design/27）并入匿名段落的行内元素的正确性：段落内的 <c>user-select</c>（none / text / all 按元素区间表生效）、
/// 与原子行内盒共存的 inside 列表标记图像、行内盒片段上的 <c>background-clip: text</c>（像素、slice 铺放与局部重绘一致性）。
/// TestTextEngine：每字符 1em 的方块字形。
/// </summary>
public class InlineCorrectnessTests
{
    sealed class Tag : ElementNode
    {
        readonly string _tag;

        public Tag(string tag, string? id = null, params Node[] children)
        {
            _tag = tag;
            Id = id;
            foreach (var c in children) Children.Add(c);
        }

        protected internal override Element CreateElement() => new Element(_tag);
    }

    const string Base = "root { font-size: 10px; line-height: 10px }";

    static PipelineHarness On(Node node, string css = "", float width = 200, float height = 100, float scale = 1) =>
        new(node, Base + css, width, height, scale, inlineFormatting: true, tableLayout: false);

    static bool Near(Color c, Color e, float tol = 0.06f) =>
        Math.Abs(c.R - e.R) <= tol && Math.Abs(c.G - e.G) <= tol && Math.Abs(c.B - e.B) <= tol && Math.Abs(c.A - e.A) <= tol;

    static readonly Color Red = Color.Parse("#ff0000"), Blue = Color.Parse("#0000ff"), White = Color.Parse("#ffffff");

    // ------------------------------------------------------------ user-select

    static void Key(PipelineHarness h, PhysicalKey key, string text) =>
        h.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, key, Shortcuts.PrimaryModifier, false, 0, TimeSpan.Zero, text));

    static void Pointer(PipelineHarness h, RawPointerEventType type, Point p, PointerButtons buttons) =>
        h.Root.Input.DispatchPointer(new RawPointerEvent(type, PointerType.Mouse, 1, p, buttons, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));

    sealed class RecordingClipboard : Clipboard
    {
        public string? Written;
        public override Task<string?> GetTextAsync() => Task.FromResult<string?>(null);
        public override Task<bool> SetTextAsync(string text)
        {
            Written = text;
            return Task.FromResult(true);
        }
    }

    [Fact]
    public void User_select_none_inside_an_anonymous_paragraph_is_neither_copied_nor_highlighted()
    {
        // 字形透明：选区画在字形之下，这样才能看到选区
        var h = On(new Div { Children = ["ab", new Span("cd") { Id = "none" }, "ef"] }, " root { color: transparent } #none { user-select: none }");
        h.Frame();
        var clipboard = new RecordingClipboard();
        h.Root.Input.Clipboard = clipboard;
        Key(h, PhysicalKey.KeyA, "a");
        Assert.Equal("abef", h.Root.Selection.SelectedText);
        Key(h, PhysicalKey.KeyC, "c");
        Assert.Equal("abef", clipboard.Written);

        h.Frame();
        using var bmp = h.Render();
        var none = h.Box("none");
        int y = (int)(none.Y + none.Height / 2);
        Assert.True(Near(bmp.GetPixel((int)none.X + 5, y), White), $"no highlight on the unselectable span: {bmp.GetPixel((int)none.X + 5, y)}");
        Assert.False(Near(bmp.GetPixel((int)none.X - 5, y), White), "highlight on the text before it");
        Assert.False(Near(bmp.GetPixel((int)none.Right + 5, y), White), "highlight on the text after it");
    }

    [Fact]
    public void User_select_text_inside_none_is_selectable_again()
    {
        var h = On(new Div
        {
            Children = ["ab", new Span { Class = "none", Children = ["cd", new Span("ef") { Class = "text" }, "gh"] }, "ij"],
        }, " .none { user-select: none } .text { user-select: text }");
        h.Frame();
        Key(h, PhysicalKey.KeyA, "a");
        Assert.Equal("abefij", h.Root.Selection.SelectedText);
    }

    [Fact]
    public void User_select_none_on_the_container_excludes_its_whole_paragraph()
    {
        // 段落本身不可选：不进入片段（与关闭模式相同），其中 user-select: text 的行内元素也随之跳过（段落级的已有行为）
        var h = On(new Div
        {
            Children = [new Text("one") { Id = "one" }, new Div { Class = "none", Children = ["xx", new Span("yy")] }, new Text("two")],
        }, " .none { user-select: none }");
        h.Frame();
        Key(h, PhysicalKey.KeyA, "a");
        Assert.Equal("one\ntwo", h.Root.Selection.SelectedText);
    }

    [Fact]
    public void User_select_all_inline_element_is_selected_as_a_unit()
    {
        var h = On(new Div { Children = ["ab ", new Span("cd ef") { Id = "all" }, " gh"] }, " #all { user-select: all }");
        h.Frame();
        var all = h.Box("all");
        var p = new Point(all.X + 25, all.Y + all.Height / 2);
        Pointer(h, RawPointerEventType.Down, p, PointerButtons.Left);
        Assert.Equal("cd ef", h.Root.Selection.SelectedText);
        // 在元素内拖动：仍是整个元素
        Pointer(h, RawPointerEventType.Move, new Point(p.X + 7, p.Y), PointerButtons.Left);
        Assert.Equal("cd ef", h.Root.Selection.SelectedText);
        // 拖出元素：从元素的另一端扩展
        Pointer(h, RawPointerEventType.Move, new Point(all.Right + 22, p.Y), PointerButtons.Left);
        Pointer(h, RawPointerEventType.Up, new Point(all.Right + 22, p.Y), PointerButtons.None);
        Assert.StartsWith("cd ef ", h.Root.Selection.SelectedText);
    }

    // ------------------------------------------------------------ inside 列表标记图像 + 原子行内盒

    static readonly string Red8 = PaintGapsTests.Png(8, 8, (_, _) => Red);

    [Fact]
    public void Inside_marker_image_shares_the_anonymous_paragraph_with_atomic_inline_boxes()
    {
        var width = new State<int>(10);
        var url = new State<string>(Red8);
        var h = On(new Lambda
        {
            Render = () => new Tag("ul", "u", new Tag("li", "a", "AB", new Div { Id = "ib", Style = $"display: inline-block; width: {width.Value}px; height: 10px; background-color: #0000ff" }, "C"))
            {
                Style = $"list-style: inside url(\"{url.Value}\")",
            },
        }, " ul { margin: 0; padding-left: 0 }", width: 200, height: 40);
        h.Frame();
        var li = h.El("a").BoundingRect;
        using (var bmp = h.Render())
        {
            Assert.True(Near(bmp.GetPixel((int)li.X + 4, (int)li.Y + 4), Red), "image at the line start");
            Assert.True(Near(bmp.GetPixel((int)li.X + 11, (int)li.Y + 4), White), "padding after the image");
        }
        // 图像 8 + 间距 7 + 「AB」20：原子盒的占位在标记图像之后
        Assert.Equal(li.X + 35, h.Box("ib").X);
        Assert.NotNull(h.Pipeline.GetMarker(h.El("a"))!.ImageUse);

        // 原子盒尺寸变化只更新占位尺寸：标记图像的占位仍是第 0 个
        width.Value = 24;
        h.Frame();
        Assert.Equal(li.X + 35, h.Box("ib").X);
        Assert.Equal(24, h.Box("ib").Width);
        var c = h.El("a").Render!.Flow!.Anonymous[0].Render!.Paragraph!;
        Assert.Equal(2, c.Layout.PlaceholderCount);
        Assert.Equal(li.X + 35 + 24, li.X + c.Layout.GetPlaceholderRect(1).Right);
        using (var bmp = h.Render())
            Assert.True(Near(bmp.GetPixel((int)li.X + 4, (int)li.Y + 4), Red), "image after the relayout");

        // 换一张尺寸不同的图像：段落文本不变（复用整形结果），标记占位的尺寸变化仍使段落重新排版
        url.Value = Red12;
        h.Frame();
        Assert.Equal(li.X + 39, h.Box("ib").X);
        using (var bmp = h.Render())
            Assert.True(Near(bmp.GetPixel((int)li.X + 10, (int)li.Y + 4), Red), "larger image");
    }

    static readonly string Red12 = PaintGapsTests.Png(12, 12, (_, _) => Red);

    // ------------------------------------------------------------ background-clip: text 作用于行内元素

    const string ClipCss = " .clt { color: transparent; background-image: linear-gradient(#ff0000, #ff0000); background-clip: text; padding: 0 6px }";
    const string RefCss = " .clt { color: #ff0000; padding: 0 6px }";

    static Node ClipScene() => new Div { Style = "width: 90px", Children = ["ab ", new Span("cd efgh") { Class = "clt", Id = "s" }, " ij"] };

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void Background_clip_text_on_an_inline_element_paints_its_glyphs(float scale)
    {
        // 参照：同样的字形直接用红色绘制。遮罩与字形逐像素重合，内边距与字形之间的空隙保持背景色
        var h = On(ClipScene(), ClipCss, 120, 40, scale);
        var r = On(ClipScene(), RefCss, 120, 40, scale);
        h.Frame();
        r.Frame();
        using var a = h.Render();
        using var b = r.Render();
        var pa = a.ToRgbaUnpremultiplied();
        var pb = b.ToRgbaUnpremultiplied();
        int bad = 0, red = 0;
        for (int i = 0; i < pa.Length; i += 4)
        {
            int d = 0;
            for (int k = 0; k < 4; k++) d = Math.Max(d, Math.Abs(pa[i + k] - pb[i + k]));
            if (d > 2) bad++;
            if (pa[i] > 200 && pa[i + 1] < 60) red++;
        }
        Assert.True(red > 50, $"red glyph pixels {red}");
        Assert.Equal(0, bad);
    }

    [Fact]
    public void Background_clip_text_on_an_inline_element_is_laid_out_as_one_strip()
    {
        // 两个片段：第一行「aaaaaa 」与第二行「bb」。slice：渐变按两个片段拼成的整条铺放，第二行的字形在渐变的末段（偏蓝），
        // 而不是每个片段各自从红开始
        var h = On(new Div { Style = "width: 70px", Children = [new Span("aaaaaa bb") { Id = "s" }] },
            " #s { color: transparent; background-image: linear-gradient(to right, #ff0000, #0000ff); background-clip: text }", 120, 40);
        h.Frame();
        using var bmp = h.Render();
        var p = Paragraphs.Containing(h.El("s"))!;
        Assert.Equal(2, p.Layout.LineCount);
        var first = bmp.GetPixel(3, 5);
        var second = bmp.GetPixel(3, 15);
        Assert.True(first.R > 0.8f && first.B < 0.2f, $"first line starts red: {first}");
        Assert.True(second.B > second.R, $"second line continues the gradient: {second}");
        Assert.True(Near(bmp.GetPixel(25, 15), White), "nothing after the second fragment");
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void Background_clip_text_on_inline_elements_repaints_like_a_full_rebuild(float scale)
    {
        const float W = 140, H = 60;
        var text = new State<string>("cd efgh");
        var before = new State<string>("ab ");
        var width = new State<int>(90);
        var from = new State<string>("#ff0000");
        var deco = new State<bool>(false);
        Node Build() => new Div
        {
            Style = $"width: {width.Value}px; margin: 3px 5px",
            Children =
            [
                before.Value, new Span(text.Value) { Class = "clt" + (deco.Value ? " pad" : ""), Id = "s", Style = $"background-image: linear-gradient(to right, {from.Value}, #0000ff)" },
                " ij ", new Span("kl") { Class = "hv" },
            ],
        };
        const string Css = Base + " .clt { color: transparent; background-clip: text } .pad { padding: 2px 5px; border: 1px solid #00aa00 }"
            + " .hv:hover { color: #aa00aa }";
        var h = new PipelineHarness(new Lambda { Render = Build }, Css, W, H, scale, inlineFormatting: true, tableLayout: false);
        h.Frame();
        var backend = new SoftwareRenderBackend();
        var px = PixelSize.FromSize(h.Pipeline.Viewport, h.Pipeline.Scale);
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(px, scale);
        long rendered = -1;
        Point? pointer = null;

        void Present()
        {
            var p = h.Pipeline;
            PixelRect? damage = null;
            if (rendered >= 0 && p.FrameVersion == rendered + 1 && p.LastDamage is { } d)
            {
                int x0 = Math.Max(0, (int)Math.Floor(d.Left * scale) - 1), y0 = Math.Max(0, (int)Math.Floor(d.Top * scale) - 1);
                int x1 = (int)Math.Ceiling(d.Right * scale) + 1, y1 = (int)Math.Ceiling(d.Bottom * scale) + 1;
                damage = d.Width <= 0 ? new PixelRect(0, 0, 0, 0) : new PixelRect(x0, y0, x1 - x0, y1 - y0);
            }
            if (p.FrameVersion != rendered && damage is not { IsEmpty: true }) target.Render(p.Frame, new RenderOptions(Color.White, damage));
            rendered = p.FrameVersion;
        }

        void Check(string what)
        {
            var fresh = new PipelineHarness(Build(), Css, W, H, scale, inlineFormatting: true, tableLayout: false);
            if (pointer is { } pt)
            {
                fresh.Move(pt.X, pt.Y);
                fresh.Frame();
            }
            using var expected = fresh.Render();
            using var full = h.Render();
            bool stale = !full.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(expected.ToRgbaUnpremultiplied());
            Assert.True(target.Bitmap.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(expected.ToRgbaUnpremultiplied()),
                $"step '{what}' differs from a full rebuild ({(stale ? "incremental frame differs" : "damage too small")}, damage {h.Pipeline.LastDamage})");
        }

        void Step(string what, Action change)
        {
            change();
            h.Frame();
            Present();
            Check(what);
        }

        Present();
        Check("mount");
        Step("text", () => text.Value = "cd efghij k");
        Step("text before", () => before.Value = "abcd ");
        Step("rewrap", () => width.Value = 64);
        Step("gradient", () => from.Value = "#00cc00");
        Step("decorations", () => deco.Value = true);
        Step("width back", () => width.Value = 110);
        Step("text shorter", () => text.Value = "c");
        // 悬停的兄弟元素改色（只重绘），最后一步：之后没有重排，悬停状态与整树重建的参照（只按最终指针命中）一致
        Step("hover sibling", () =>
        {
            var kl = h.Root.RootElement.Children[0].Children[^1].BoundingRect;
            pointer = new Point(kl.X + 3, kl.Y + 3);
            h.Move(pointer.Value.X, pointer.Value.Y);
        });
    }
}
