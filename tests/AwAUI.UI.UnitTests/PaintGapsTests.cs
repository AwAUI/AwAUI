using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using Xunit.Abstractions;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 绘制缺口：border-image（九宫格与铺放、outset、替代 border-style、-webkit-border-image）、conic-gradient 背景、
/// background-clip: text、圆角盒上分边的 dashed / dotted、list-style-image。像素断言、增量 / 整帧一致性与开销。
/// 盒局部坐标下移动复用与整树重建的逐位一致见 <see cref="BoxLocalPaintTests"/>（其中加入了这些装饰）。
/// </summary>
public class PaintGapsTests
{
    readonly ITestOutputHelper _out;

    public PaintGapsTests(ITestOutputHelper output) => _out = output;

    static bool Near(Color c, Color e, float tol = 0.06f) =>
        Math.Abs(c.R - e.R) <= tol && Math.Abs(c.G - e.G) <= tol && Math.Abs(c.B - e.B) <= tol && Math.Abs(c.A - e.A) <= tol;

    static void Is(Color expected, Color actual, string where, float tol = 0.06f) =>
        Assert.True(Near(actual, expected, tol), $"{where}: expected {expected}, actual {actual}");

    static readonly Color Red = Color.Parse("#ff0000"), Green = Color.Parse("#00ff00"), Blue = Color.Parse("#0000ff"),
        Yellow = Color.Parse("#ffff00"), White = Color.Parse("#ffffff"), Black = Color.Parse("#000000");

    /// <summary>每个像素由 <paramref name="color"/> 给出的 PNG（data: URI）。</summary>
    internal static string Png(int w, int h, Func<int, int, Color> color)
    {
        var rgba = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var c = color(x, y);
            int i = (y * w + x) * 4;
            rgba[i] = (byte)Math.Round(c.R * 255);
            rgba[i + 1] = (byte)Math.Round(c.G * 255);
            rgba[i + 2] = (byte)Math.Round(c.B * 255);
            rgba[i + 3] = (byte)Math.Round(c.A * 255);
        }
        using var bmp = Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(w, h));
        return "data:image/png;base64," + Convert.ToBase64String(AwAUI.Imaging.PngCodec.Encode(bmp));
    }

    /// <summary>30×30 的九宫格源图：角 10×10 为红，上下边块为绿，左右边块为蓝，中间为黄。</summary>
    internal static readonly string Nine = Png(30, 30, (x, y) =>
    {
        bool cx = x >= 10 && x < 20, cy = y >= 10 && y < 20;
        if (cx && cy) return Yellow;
        if (cx) return Green;
        if (cy) return Blue;
        return Red;
    });

    /// <summary>
    /// 3×3 的切片源图（每块 1 像素）：上边块是绿；用于数铺放的图块——上边块再分成左黑右绿两半时用 <see cref="Striped"/>。
    /// </summary>
    static readonly string Striped = Png(6, 6, (x, y) =>
    {
        // 切片 2：角 2×2 红；上下边块 2×2（左列黑、右列绿）；左右边块蓝；中间黄
        bool cx = x >= 2 && x < 4, cy = y >= 2 && y < 4;
        if (cx && cy) return Yellow;
        if (cx) return x == 2 ? Black : Green;
        if (cy) return Blue;
        return Red;
    });

    static PipelineHarness Box(string style, float width = 200, float height = 150, float scale = 1, string? css = null) =>
        new(new Div { Id = "box", Style = "position: absolute; left: 20px; top: 20px; box-sizing: content-box; " + style }, css, width: width, height: height, scale: scale);

    /// <summary>整个帧（含嵌套列表）中各种命令的数目。</summary>
    static Dictionary<DrawOp, int> CountOps(DisplayList list)
    {
        var counts = new Dictionary<DrawOp, int>();
        void Walk(DisplayList l)
        {
            var r = l.GetReader();
            while (r.MoveNext())
            {
                counts[r.Op] = counts.TryGetValue(r.Op, out int n) ? n + 1 : 1;
                if (r.Op == DrawOp.DrawDisplayList) Walk(r.GetResource<DisplayList>(r.Read<DrawDisplayListCmd>().DisplayListRef));
            }
        }
        Walk(list);
        return counts;
    }

    static int Count(Dictionary<DrawOp, int> c, DrawOp op) => c.TryGetValue(op, out int n) ? n : 0;

    static int Total(Dictionary<DrawOp, int> c) => c.Values.Sum() - Count(c, DrawOp.DrawDisplayList);

    static string? FirstDifference(Bitmap a, Bitmap b)
    {
        var pa = a.ToRgbaUnpremultiplied();
        var pb = b.ToRgbaUnpremultiplied();
        if (pa.AsSpan().SequenceEqual(pb)) return null;
        int first = 0;
        while (pa[first] == pb[first]) first++;
        int i = first & ~3, w = a.Width;
        return $"first differing pixel ({i / 4 % w},{i / 4 / w}) {pa[i]},{pa[i + 1]},{pa[i + 2]},{pa[i + 3]} vs {pb[i]},{pb[i + 1]},{pb[i + 2]},{pb[i + 3]}";
    }

    // ------------------------------------------------------------ border-image：绘制

    [Fact]
    public void Border_image_stretches_nine_slices_and_replaces_the_border_style()
    {
        var h = Box($"width: 60px; height: 40px; border: 10px solid black; border-image: url(\"{Nine}\") 10");
        using var bmp = h.Render();
        // 边框盒 (20,20)–(100,80)
        Is(Red, bmp.GetPixel(25, 25), "top-left corner");
        Is(Red, bmp.GetPixel(95, 75), "bottom-right corner");
        Is(Green, bmp.GetPixel(60, 25), "top edge");
        Is(Green, bmp.GetPixel(60, 75), "bottom edge");
        Is(Blue, bmp.GetPixel(25, 50), "left edge");
        Is(Blue, bmp.GetPixel(95, 50), "right edge");
        // 没有 fill：中间不画（白色背景）
        Is(White, bmp.GetPixel(60, 50), "middle");
    }

    [Fact]
    public void Fill_paints_the_middle_and_webkit_border_image_implies_it()
    {
        using (var bmp = Box($"width: 60px; height: 40px; border: 10px solid; border-image: url(\"{Nine}\") 10 fill").Render())
            Is(Yellow, bmp.GetPixel(60, 50), "fill");
        using (var bmp = Box($"width: 60px; height: 40px; border: 10px solid; -webkit-border-image: url(\"{Nine}\") 10").Render())
            Is(Yellow, bmp.GetPixel(60, 50), "-webkit-border-image");
    }

    [Fact]
    public void Border_image_is_drawn_even_without_a_border_style_when_widths_are_explicit()
    {
        // border-style: none 时 border-width 计算为 0：数宽度为 0，显式长度的 border-image-width 仍画（画在内边距区里）
        using var bmp = Box($"width: 60px; height: 40px; border-image: url(\"{Nine}\") 10 / 10px").Render();
        Is(Red, bmp.GetPixel(25, 25), "corner");
        Is(Green, bmp.GetPixel(50, 25), "top edge");
    }

    [Fact]
    public void Outset_extends_the_image_and_the_ink()
    {
        var h = Box($"width: 60px; height: 40px; border: 10px solid; border-image: url(\"{Nine}\") 10 / 10px / 5px");
        using var bmp = h.Render();
        // 区域外扩 5px：(15,15)–(105,85)
        Is(Red, bmp.GetPixel(16, 16), "outset corner");
        Is(Green, bmp.GetPixel(60, 16), "outset top edge");
        Is(White, bmp.GetPixel(13, 13), "beyond the outset");
        var ink = RenderBox.Get(h.El("box")).Ink;
        Assert.True(ink.Left <= 15 && ink.Top <= 15 && ink.Right >= 105 && ink.Bottom >= 85, $"ink {ink}");
    }

    [Fact]
    public void Border_image_width_number_auto_and_scale_down()
    {
        // 数：2 × border-width（5px）= 10px
        using (var bmp = Box($"width: 60px; height: 40px; border: 5px solid; border-image: url(\"{Nine}\") 10 / 2").Render())
        {
            Is(Red, bmp.GetPixel(29, 29), "number width corner");
            Is(Green, bmp.GetPixel(50, 29), "number width edge");
        }
        // auto：切片的固有尺寸（10px）
        using (var bmp = Box($"width: 60px; height: 40px; border: 2px solid; border-image: url(\"{Nine}\") 10 / auto").Render())
            Is(Red, bmp.GetPixel(29, 29), "auto width corner");
        // 上下之和 60px 超过区域高 30px：等比缩小一半 → 角 15px
        using (var bmp = Box($"width: 30px; height: 30px; border: 0 solid; border-image: url(\"{Nine}\") 10 / 30px").Render())
        {
            Is(Red, bmp.GetPixel(20 + 14, 20 + 14), "scaled corner");
            Is(Red, bmp.GetPixel(20 + 16, 20 + 16), "scaled opposite corner");
        }
    }

    /// <summary>上边块（2×2，左列黑右列绿）的铺放：数上边一行里黑→绿的转换次数即图块数。</summary>
    static int TopTiles(Bitmap bmp, int left, int right, int y)
    {
        int tiles = 0;
        bool wasBlack = false;
        for (int x = left; x < right; x++)
        {
            var c = bmp.GetPixel(x, y);
            bool black = c.R < 0.3f && c.G < 0.3f && c.B < 0.3f;
            if (black && !wasBlack) tiles++;
            wasBlack = black;
        }
        return tiles;
    }

    [Fact]
    public void Repeat_round_and_space_tile_the_edges()
    {
        // 边框 4px：上边块 2×2 缩放到 4×4；边区宽 = 100 − 2×4 = 92px
        const string common = "width: 92px; height: 20px; border: 4px solid; border-image: url(\"{0}\") 2 ";
        using (var bmp = Box(string.Format(common, Striped) + "round").Render())
            Assert.Equal(23, TopTiles(bmp, 24, 116, 21));   // 92 / 4 = 23 块整
        using (var bmp = Box(string.Format(common, Striped) + "repeat").Render())
        {
            // 居中：92 / 4 = 23 块，中线上是一块的中心；两端各是完整的块
            Assert.InRange(TopTiles(bmp, 24, 116, 21), 23, 24);
        }
        using (var bmp = Box(string.Format(common, Striped) + "stretch").Render())
            Assert.Equal(1, TopTiles(bmp, 24, 116, 21));
        using (var bmp = Box("width: 90px; height: 20px; border: 4px solid; border-image: url(\"" + Striped + "\") 2 space").Render())
        {
            // 边区 90px 放 22 块（88px），余 2px 均分到 23 个空隙
            Assert.Equal(22, TopTiles(bmp, 24, 114, 21));
        }
    }

    [Fact]
    public void Gradient_border_image_uses_the_area_as_its_size()
    {
        using var bmp = Box("width: 60px; height: 60px; border: 10px solid; border-image: linear-gradient(#ff0000, #0000ff) 10").Render();
        // 上边取渐变顶部的 10px（偏红），下边取底部（偏蓝）；中间不画
        var top = bmp.GetPixel(60, 25);
        var bottom = bmp.GetPixel(60, 95);
        Assert.True(top.R > 0.8f && top.B < 0.2f, $"top {top}");
        Assert.True(bottom.B > 0.8f && bottom.R < 0.2f, $"bottom {bottom}");
        Is(White, bmp.GetPixel(60, 60), "middle");
    }

    [Fact]
    public void Unavailable_image_falls_back_to_the_border_style()
    {
        // 无法解码的地址：按 border-style 画实线边框（规范：图像不能显示时使用边框样式）
        using var bmp = Box("width: 60px; height: 40px; border: 10px solid #0000ff; border-image: url(\"data:image/png;base64,AAAA\") 10").Render();
        Is(Blue, bmp.GetPixel(25, 25), "fallback border");
    }

    [Fact]
    public void Small_repeated_bitmap_tiles_are_drawn_as_strips_with_bounded_commands()
    {
        // 边框 2px：2×2 的边块缩放为 2px 一块（左黑右绿各 1px），铺满 3996px 的边要 1998 块——每块一条命令就是 ~4000 条（四边）；
        // 条带位图让每条命令覆盖 ≥ 64 个设备像素
        var h = Box($"width: 4000px; height: 30px; border: 2px solid; border-image: url(\"{Striped}\") 2 repeat", width: 4100, height: 80);
        var ops = CountOps(h.Pipeline.Frame);
        int images = Count(ops, DrawOp.DrawImage);
        _out.WriteLine($"border-image repeat 4000px: DrawImage {images}, total {Total(ops)}");
        Assert.True(images < 300, $"{images} DrawImage commands");
        using var bmp = h.Render();
        Assert.InRange(TopTiles(bmp, 22, 4018, 21), 1997, 1999);
    }

    [Fact]
    public void Border_image_tiles_outside_the_viewport_are_culled()
    {
        var h = Box($"width: 20000px; height: 30px; border: 8px solid; border-image: url(\"{Nine}\") 10 / 8px space", width: 200, height: 80);
        var ops = CountOps(h.Pipeline.Frame);
        _out.WriteLine($"border-image space 20000px in a 200px viewport: DrawImage {Count(ops, DrawOp.DrawImage)}");
        Assert.True(Count(ops, DrawOp.DrawImage) < 40);
    }

    // ------------------------------------------------------------ conic-gradient

    [Fact]
    public void Conic_gradient_background_is_painted()
    {
        // 饼图：0–25% 红、25–60% 绿、其余蓝，0deg 向上、顺时针
        using var bmp = Box("width: 100px; height: 100px; background: conic-gradient(#ff0000 0 25%, #00ff00 0 60%, #0000ff 0)").Render();
        Is(Red, bmp.GetPixel(70 + 20, 70 - 20), "upper right");
        Is(Green, bmp.GetPixel(70 + 20, 70 + 20), "lower right");
        Is(Blue, bmp.GetPixel(70 - 20, 70 - 20), "upper left");
    }

    [Fact]
    public void Conic_from_at_and_repeating()
    {
        // from 90deg：起点在右侧；at 0 0：圆心在左上角，整个盒落在第二象限（90°–180°）
        using (var bmp = Box("width: 100px; height: 100px; background: conic-gradient(from 90deg at 0 0, #ff0000 0 25%, #0000ff 0)").Render())
            Is(Red, bmp.GetPixel(70, 70), "from/at");
        // 重复：每 1/8 圈红蓝各半；右上方 22.5° 处是蓝、10° 处是红
        using (var bmp = Box("width: 100px; height: 100px; background: repeating-conic-gradient(#ff0000 0 6.25%, #0000ff 0 12.5%)").Render())
        {
            static Point Dir(double deg) => new(70 + 30 * (float)Math.Sin(deg * Math.PI / 180), 70 - 30 * (float)Math.Cos(deg * Math.PI / 180));
            var a = Dir(10);
            var b = Dir(35);
            var c = Dir(55);
            Is(Red, bmp.GetPixel((int)a.X, (int)a.Y), "10deg");
            Is(Blue, bmp.GetPixel((int)b.X, (int)b.Y), "35deg");
            Is(Red, bmp.GetPixel((int)c.X, (int)c.Y), "55deg");
        }
    }

    // ------------------------------------------------------------ background-clip: text

    const string ClipText = "position: absolute; left: 10px; top: 10px; font-size: 20px; line-height: 20px; color: transparent;"
                            + " background: linear-gradient(90deg, #ff0000, #0000ff); background-clip: text";

    [Fact]
    public void Background_clip_text_paints_only_inside_the_glyphs_of_descendants()
    {
        // 方块字体：每个字符一个 1em 方块（上伸 0.8em）；空格没有字形
        var h = new PipelineHarness(new Text { Id = "t", Style = ClipText, Children = ["a ", new Span("b")] }, width: 120, height: 60);
        using var bmp = h.Render();
        // 字形 a：x 10–30，y 10–30；空格 30–50；b（后代 span）50–70
        var a = bmp.GetPixel(15, 20);
        Assert.True(a.R > 0.7f && a.B < 0.4f, $"glyph a {a}");
        Is(White, bmp.GetPixel(40, 20), "space between glyphs");
        var b = bmp.GetPixel(60, 20);
        Assert.True(b.A > 0.9f && !Near(b, White), $"glyph b {b}");
        Is(White, bmp.GetPixel(80, 20), "after the text");
    }

    [Fact]
    public void Webkit_background_clip_text_is_an_alias_and_background_color_follows_the_bottom_layer()
    {
        var h = new PipelineHarness(new Text("a b")
        {
            Style = "position: absolute; left: 10px; top: 10px; font-size: 20px; line-height: 20px; -webkit-text-fill-color: transparent;"
                    + " background-color: #00ff00; -webkit-background-clip: text"
        }, width: 120, height: 60);
        using var bmp = h.Render();
        Is(Green, bmp.GetPixel(15, 20), "glyph");
        Is(White, bmp.GetPixel(40, 20), "gap");
    }

    [Fact]
    public void Background_clip_text_updates_when_descendant_text_changes_incrementally()
    {
        var text = new State<string>("ab");
        Node Build() => new Div
        {
            Id = "d",
            Style = ClipText + "; width: 100px; height: 30px",
            Children = [new Text(text.Value) { Id = "inner" }],
        };
        var h = new PipelineHarness(new Lambda { Render = Build }, width: 140, height: 60);
        h.Frame();
        using (h.Render()) { }
        text.Value = "a bc";
        h.Frame();
        using var incremental = h.Render();
        var fresh = new PipelineHarness(new Lambda { Render = Build }, width: 140, height: 60);
        using var full = fresh.Render();
        Assert.Null(FirstDifference(incremental, full));
        Is(White, incremental.GetPixel(40, 20), "new space");
    }

    // ------------------------------------------------------------ 圆角上分边的 dashed / dotted

    [Fact]
    public void Per_side_dashed_on_a_rounded_box_has_gaps_and_keeps_side_colors()
    {
        var h = Box("width: 160px; height: 100px; border-style: dashed; border-width: 4px; border-color: #ff0000 #00ff00 #0000ff #000000; border-radius: 20px",
            width: 240, height: 160);
        using var bmp = h.Render();
        // 上边（y = 22）：有红色段，也有露出白色背景的空隙
        int red = 0, white = 0;
        for (int x = 50; x < 150; x++)
        {
            var c = bmp.GetPixel(x, 22);
            if (Near(c, Red, 0.1f)) red++;
            else if (Near(c, White, 0.1f)) white++;
        }
        Assert.True(red > 20 && white > 20, $"top: red {red}, white {white}");
        // 各边保持自己的颜色；圆角弧上也有虚线（不是被画成实线环）
        int arcGaps = 0;
        for (int i = 0; i <= 20; i++)
        {
            double t = i / 20.0 * Math.PI / 2;
            int x = (int)(20 + 20 - 18 * Math.Cos(t)), y = (int)(20 + 20 - 18 * Math.Sin(t));
            if (Near(bmp.GetPixel(x, y), White, 0.15f)) arcGaps++;
        }
        Assert.True(arcGaps > 0, "the top-left arc is dashed");
    }

    [Fact]
    public void Per_side_dotted_on_a_rounded_box_draws_round_dots()
    {
        using var bmp = Box("width: 100px; height: 60px; border: 6px dotted #0000ff; border-left-color: #ff0000; border-radius: 16px", width: 200, height: 120).Render();
        int blue = 0, gaps = 0;
        for (int x = 40; x < 120; x++)
        {
            var c = bmp.GetPixel(x, 23);
            if (Near(c, Blue, 0.15f)) blue++;
            else if (Near(c, White, 0.15f)) gaps++;
        }
        Assert.True(blue > 10 && gaps > 10, $"blue {blue}, gaps {gaps}");
    }

    // ------------------------------------------------------------ list-style-image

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

    static readonly string Red8 = Png(8, 8, (_, _) => Red);

    [Fact]
    public void List_style_image_replaces_the_marker_text_outside()
    {
        var h = new PipelineHarness(new Tag("ul", "u", new Tag("li", "a", "A")),
            $"root {{ font-size: 10px; line-height: 10px }} ul {{ margin: 0; padding-left: 40px; list-style-image: url(\"{Red8}\") }}", width: 120, height: 40);
        h.Frame();
        var marker = h.Pipeline.GetMarker(h.El("a"))!;
        Assert.NotNull(marker.ImageUse);
        // 标记盒：图像 8px + 7px 间距，紧贴列表项边框盒的左侧
        var li = h.El("a").BoundingRect;
        Assert.Equal(15, marker.BoundingRect.Width);
        Assert.Equal(li.X, marker.BoundingRect.Right);
        using var bmp = h.Render();
        // 图像底边在基线上（方块字体：基线在行顶之下 8px）
        Is(Red, bmp.GetPixel((int)(li.X - 15 + 4), (int)li.Y + 4), "image");
        Is(White, bmp.GetPixel((int)(li.X - 3), (int)li.Y + 4), "padding after the image");
    }

    [Fact]
    public void List_style_image_inside_joins_the_first_line()
    {
        var h = new PipelineHarness(new Tag("ul", "u", new Tag("li", "a", "AB")),
            $"root {{ font-size: 10px; line-height: 10px }} ul {{ margin: 0; padding-left: 0; list-style: inside url(\"{Red8}\") square }}", width: 120, height: 40);
        using var bmp = h.Render();
        var li = h.El("a").BoundingRect;
        Is(Red, bmp.GetPixel((int)li.X + 4, (int)li.Y + 4), "image at the line start");
        // 文字在图像 + 7px 间距之后：x = 15 处是第一个方块字（深色文字），间距处是背景
        var glyph = bmp.GetPixel((int)li.X + 16, (int)li.Y + 4);
        Assert.True(glyph.R < 0.3f && glyph.G < 0.3f && glyph.B < 0.3f, $"text after the image {glyph}");
        Is(White, bmp.GetPixel((int)li.X + 11, (int)li.Y + 4), "padding after the image");
    }

    [Fact]
    public void Unavailable_list_style_image_falls_back_to_the_type_and_releases_on_change()
    {
        var url = new State<string>("data:image/png;base64,AAAA");
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Tag("ul", "u", new Tag("li", "a", "A")) { Style = $"list-style: url(\"{url.Value}\") decimal" },
        }, "root { font-size: 10px; line-height: 10px }", width: 120, height: 40);
        h.Frame();
        var marker = h.Pipeline.GetMarker(h.El("a"))!;
        Assert.Null(marker.ImageUse);
        Assert.Equal("1. ", marker.Text);
        url.Value = Red8;
        h.Frame();
        Assert.NotNull(h.Pipeline.GetMarker(h.El("a"))!.ImageUse);
        int before = h.Root.Images.Count;
        url.Value = "data:image/png;base64,AAAA";
        h.Frame();
        // 旧图像的登记已释放（只剩新地址的一项）
        Assert.Equal(before, h.Root.Images.Count);
        Assert.Null(h.Pipeline.GetMarker(h.El("a"))!.ImageUse);
    }

    [Fact]
    public void List_style_image_with_type_none_still_generates_the_marker()
    {
        var h = new PipelineHarness(new Tag("ul", "u", new Tag("li", "a", "A")),
            $"root {{ font-size: 10px; line-height: 10px }} ul {{ padding-left: 40px; list-style: none url(\"{Red8}\") }}", width: 120, height: 40);
        h.Frame();
        Assert.NotNull(h.Pipeline.GetMarker(h.El("a"))?.ImageUse);
    }

    // ------------------------------------------------------------ 黄金图

    /// <summary>全部新装饰的端到端黄金图（1x 与 2x）：九宫格 round / space / fill / outset、渐变边框图像、锥形与重复锥形渐变、
    /// background-clip: text（含后代文字）、圆角盒上分边的 dashed / dotted / 混合样式、list-style-image（outside / inside / 渐变）。</summary>
    [Theory]
    [InlineData(1f, "ui-paint-gaps")]
    [InlineData(2f, "ui-paint-gaps@2x")]
    public void Paint_gaps_golden(float scale, string name)
    {
        string css = $$"""
            root { background-color: #ffffff; padding: 10px; font-size: 10px; line-height: 12px; }
            .grid { display: flex; flex-wrap: wrap; gap: 10px; width: 420px; }
            .grid > div, .grid > text { box-sizing: border-box; width: 96px; height: 60px; }
            .b1 { border: 10px solid; border-image: url("{{Nine}}") 10 round; }
            .b2 { border: 8px solid; border-image: url("{{Striped}}") 2 fill / 8px / 3px space; }
            .b3 { border: 6px solid; border-image: linear-gradient(135deg, #f43f5e, #f59e0b, #10b981, #3b82f6) 1; }
            .c1 { border-radius: 50%; background: conic-gradient(from 45deg, #ef4444 0 30%, #22c55e 0 55%, #3b82f6 0); }
            .c2 { background: repeating-conic-gradient(from 15deg at 30% 40%, #111827 0 8%, #fde68a 0 16%); }
            .t1 { padding: 4px; font-size: 18px; line-height: 20px; color: transparent;
                  background-image: linear-gradient(90deg, #7c3aed, #db2777); -webkit-background-clip: text; }
            .d1 { border-style: dashed; border-width: 3px; border-color: #ef4444 #22c55e #3b82f6 #111827; border-radius: 18px; }
            .d2 { border: 5px dotted #2563eb; border-top-color: #dc2626; border-radius: 26px / 18px; }
            .d3 { border-style: dashed solid dotted double; border-width: 4px 2px 5px 6px; border-color: #9333ea #0d9488 #ea580c #4b5563; border-radius: 14px 0 22px 8px; }
            ul { margin: 0; padding-left: 26px; width: 180px; list-style-image: url("{{Red8}}"); }
            .in { list-style: inside linear-gradient(#22c55e, #0ea5e9); }
            """;
        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Div
                {
                    Class = "grid", Children =
                    [
                        new Div { Class = "b1" }, new Div { Class = "b2" }, new Div { Class = "b3" }, new Div { Class = "c1" },
                        new Div { Class = "c2" }, new Text { Class = "t1", Children = ["Ab ", new Span("c")] }, new Div { Class = "d1" }, new Div { Class = "d2" },
                        new Div { Class = "d3" },
                    ],
                },
                new Tag("ul", null, new Tag("li", null, "one"), new Tag("li", null, "two"), new Div { Class = "in", Children = [new Tag("li", null, "three")] }),
            ],
        }, css, width: 450, height: 300, scale: scale);
        using var bmp = h.Render();
        PipelineGoldenTests.AssertMatches(name, bmp);
    }

    // ------------------------------------------------------------ 开销

    const string Features = "position: absolute; box-sizing: border-box; width: 300px; height: 80px; padding: 10px; font-size: 16px; line-height: 20px;";

    static Node Scene(int variant)
    {
        var children = new NodeList();
        for (int i = 0; i < 4; i++)
        {
            string style = Features + $"left: 10px; top: {10 + i * 90}px;" + (i switch
            {
                0 => variant == 0 ? "border: 8px solid #333333" : $"border: 8px solid #333333; border-image: url(\"{Nine}\") 10 round",
                1 => variant == 0 ? "border-radius: 12px; border: 4px dashed #ff0000" : "border-radius: 12px; border: 4px dashed #ff0000; border-left-color: #0000ff",
                2 => variant == 0 ? "background: linear-gradient(#ff0000, #0000ff)" : "background: conic-gradient(#ff0000, #0000ff, #ff0000)",
                _ => variant == 0 ? "background: linear-gradient(#ff0000, #0000ff); color: #000000" : "background: linear-gradient(#ff0000, #0000ff); background-clip: text; color: transparent",
            });
            children.Add(new Text("feature " + i) { Style = style });
        }
        return new Div { Children = children };
    }

    [Fact]
    public void Measured_costs_of_the_new_decorations()
    {
        int[] totals = new int[2];
        long[] rerecord = new long[2];
        long[] raster = new long[2];
        for (int v = 0; v < 2; v++)
        {
            var state = new State<int>(0);
            var h = new PipelineHarness(new Lambda { Render = () => { _ = state.Value; return Scene(v); } }, width: 340, height: 380);
            h.Frame();
            var ops = CountOps(h.Pipeline.Frame);
            totals[v] = Total(ops);
            _out.WriteLine($"variant {v}: commands {totals[v]}, layers {Count(ops, DrawOp.PushLayer)}, images {Count(ops, DrawOp.DrawImage)}, clips {Count(ops, DrawOp.ClipPath)}");
            // 整帧重录（InvalidateAll）一次的分配（预热一次）
            h.Pipeline.InvalidateAll();
            h.Frame();
            long before = GC.GetAllocatedBytesForCurrentThread();
            h.Pipeline.InvalidateAll();
            h.Frame();
            rerecord[v] = GC.GetAllocatedBytesForCurrentThread() - before;
            // 稳态光栅化（同一帧再光栅一次：离屏图层位图、渐变行缓存复用）
            var backend = new AwAUI.Render.SoftwareRenderBackend();
            using var target = (AwAUI.Render.BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(340, 380), 1);
            target.Render(h.Pipeline.Frame, new RenderOptions(Color.White));
            target.Render(h.Pipeline.Frame, new RenderOptions(Color.White));
            // 取三次中的最小值：JIT 分层升级等一次性分配会偶尔落在某一帧上（CI 上见过多出约 3.7 KB）
            raster[v] = long.MaxValue;
            for (int round = 0; round < 3; round++)
            {
                before = GC.GetAllocatedBytesForCurrentThread();
                target.Render(h.Pipeline.Frame, new RenderOptions(Color.White));
                raster[v] = Math.Min(raster[v], GC.GetAllocatedBytesForCurrentThread() - before);
            }
            _out.WriteLine($"variant {v}: re-record {rerecord[v]} B, steady raster {raster[v]} B");
            // 无变化的帧：不重录、不分配
            before = GC.GetAllocatedBytesForCurrentThread();
            h.Frame();
            long idle = GC.GetAllocatedBytesForCurrentThread() - before;
            _out.WriteLine($"variant {v}: idle frame {idle} B");
            Assert.True(idle < 2048, $"idle frame allocated {idle} B");
        }
        // 稳态光栅化：新装饰（图层、锥形渐变、条带位图）不引入逐帧分配
        Assert.True(raster[1] <= raster[0] + 4096, $"steady raster: baseline {raster[0]} B, features {raster[1]} B");
        Assert.True(totals[1] < totals[0] + 120, $"commands: baseline {totals[0]}, features {totals[1]}");
    }

    [Fact]
    public void Plain_boxes_record_the_same_commands_as_before()
    {
        // 不使用新特性的元素零额外开销：直角实线边框 + 纯色背景只有两条填充命令，没有图层与平移
        var h = Box("width: 60px; height: 40px; border: 2px solid #000000; background: #ffeeee");
        var ops = CountOps(h.Pipeline.Frame);
        Assert.Equal(0, Count(ops, DrawOp.PushLayer));
        Assert.Equal(0, Count(ops, DrawOp.DrawImage));
        Assert.Equal(0, Count(ops, DrawOp.ClipPath));
        Assert.Null(h.El("box").BackgroundImages);
    }
}
