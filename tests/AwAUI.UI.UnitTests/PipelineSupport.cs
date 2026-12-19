using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 行内格式化的早期用例把 <c>b / i / a / u / code / mark</c> 当作「没有外观的行内元素」，与 <c>Text + Span</c> 的参照逐像素比较。
/// 行内开关开启时 <see cref="InlineStyleSheet"/> 给这些短语元素加上了浏览器的 UA 外观（粗体、斜体、链接色 ...），这段作者样式把它们恢复为继承值，
/// 保持用例原意；选择器都包在 <c>:where()</c> 里（特异性 0），用例自己的样式总能覆盖。关闭模式下这些声明与继承值 / 初始值相同，不改变结果。
/// </summary>
static class InlineTestCss
{
    public const string NeutralPhrasing =
        ":where(b, strong) { font-weight: inherit } :where(i, em) { font-style: inherit } :where(u) { text-decoration: none } "
        + ":where(code) { font-family: inherit } :where(mark) { background-color: transparent; color: inherit } "
        + ":where(a) { color: inherit; text-decoration: none; cursor: inherit } ";
}

/// <summary>帧管线测试的装配：<see cref="TestTextEngine"/>（每字符 1em 的方块字体，结果只取决于字符数）+ 内存中的 UIRoot。</summary>
sealed class PipelineHarness
{
    public readonly UIRoot Root;
    public readonly RenderPipeline Pipeline;
    public readonly TextEngine Text;
    public int FrameRequests;

    readonly Node _node;

    /// <param name="includeAppStyleSheets">
    /// 是否把进程级的 <see cref="AppStyleSheets"/> 加入本管线。默认 <c>false</c>：进程级登记项会在帧开始时
    /// 以 Author 来源加入级联，后加入的规则在特异性相同时胜出，与并行运行的其他测试类互相污染
    /// （<c>AppStyleSheetLiveTests</c> 会全局登记 <c>.a { color: red }</c> 之类的规则）。
    /// 只有显式测试全局样式表的测试才传 <c>true</c>。
    /// </param>
    /// <param name="inlineFormatting">
    /// 开启行内格式化上下文（<see cref="RenderPipeline.InlineFormattingEnabled"/>）。null 取管线的默认值（默认开启；环境变量
    /// <c>AWAUI_NEW_LAYOUT=0</c> 时与表格布局一起关闭），显式的 true / false 总是生效。
    /// </param>
    /// <param name="tableLayout">表格布局（<see cref="RenderPipeline.TableLayoutEnabled"/>）：null 取管线的默认值（同上），显式的 true / false 总是生效。</param>
    public PipelineHarness(Node node, string? css = null, float width = 400, float height = 300, float scale = 1, bool defaultSheet = true, bool deferMount = false, TextEngine? engine = null,
        bool includeAppStyleSheets = false, bool? inlineFormatting = null, bool? tableLayout = null)
    {
        _node = node;
        Text = engine ?? new TestTextEngine();
        Pipeline = new RenderPipeline(Text, includeDefaultStyleSheet: defaultSheet);
        Pipeline.IncludeAppStyleSheets = includeAppStyleSheets;
        if (inlineFormatting is { } inline) Pipeline.InlineFormattingEnabled = inline;
        if (tableLayout is { } tables) Pipeline.TableLayoutEnabled = tables;
        if (css is not null) Pipeline.AddStyleSheet(css, "test.css");
        Pipeline.SetViewport(new Size(width, height), scale);
        Root = new UIRoot { Pipeline = Pipeline };
        Root.FrameRequested += _ => FrameRequests++;
        if (!deferMount) MountNow();
    }

    /// <summary>挂载（构造时 <c>deferMount</c> 为 true 时，先配置根——如时钟——再调用它）。</summary>
    public void MountNow() => Root.Mount(_node is Component ? _node : new Lambda { Render = () => _node });

    public Element El(string id) => Root.RootElement.ById(id);

    public Rect Box(string id) => El(id).BoundingRect;

    /// <summary>执行帧直到没有脏标记与待重建组件（最多 10 帧）。</summary>
    public void Frame()
    {
        for (int i = 0; i < 10; i++)
        {
            Root.RunFrame();
            if (!Root.NeedsFrame) return;
        }
    }

    public void Move(float x, float y) =>
        Root.Input.DispatchPointer(new Platform.RawPointerEvent(Platform.RawPointerEventType.Move, Platform.PointerType.Mouse, 1, new Point(x, y),
            Platform.PointerButtons.None, Platform.PointerButtons.None, Platform.KeyModifiers.None, TimeSpan.Zero));

    public void Click(float x, float y)
    {
        var p = new Point(x, y);
        Root.Input.DispatchPointer(new Platform.RawPointerEvent(Platform.RawPointerEventType.Down, Platform.PointerType.Mouse, 1, p,
            Platform.PointerButtons.Left, Platform.PointerButtons.Left, Platform.KeyModifiers.None, TimeSpan.Zero));
        Root.Input.DispatchPointer(new Platform.RawPointerEvent(Platform.RawPointerEventType.Up, Platform.PointerType.Mouse, 1, p,
            Platform.PointerButtons.Left, Platform.PointerButtons.None, Platform.KeyModifiers.None, TimeSpan.Zero));
    }

    /// <summary>用软件后端把当前帧光栅化到离屏位图。</summary>
    public Bitmap Render(Color? clear = null)
    {
        // 黄金图要跨系统一致：Windows 上默认用 DirectWrite 光栅化字形，抗锯齿与跨平台光栅器不同（与 RenderTests 的 portableText 一致）
        var backend = new SoftwareRenderBackend { UseNativeGlyphRasterization = false };
        var px = PixelSize.FromSize(Pipeline.Viewport, Pipeline.Scale);
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(px, Pipeline.Scale);
        target.Render(Pipeline.Frame, new RenderOptions(clear ?? Color.White, visualSlots: Pipeline.VisualSlots));
        var copy = new Bitmap(px);
        target.Bitmap.CopyTo(copy);
        return copy;
    }
}

/// <summary>按节点查它所在的段落，两种模式通用（design/27）。</summary>
static class Paragraphs
{
    /// <summary>
    /// 包含节点文字的段落：节点自己的段落（text、关闭行内格式化时的 span 与容器中的匿名文本段落）；开启行内格式化时容器中的文本节点与行内元素
    /// 没有自己的段落，取最近的行内上下文根中、元素区间表含有该节点的匿名段落。
    /// </summary>
    public static TextParagraph? Containing(Element node)
    {
        if (node.Render?.Paragraph is { } own) return own;
        for (var c = node.Parent; c is not null; c = c.Parent)
        {
            if (c.Render?.Flow is not { } flow) continue;
            foreach (var anon in flow.Anonymous)
                if (anon.Render?.Paragraph is { Ranges: { } ranges } p)
                    foreach (var r in ranges)
                        if (ReferenceEquals(r.Element, node)) return p;
            return null;
        }
        return null;
    }
}

/// <summary>
/// 黄金图的两种布局模式：默认开启新布局（未设 <c>AWAUI_NEW_LAYOUT=0</c>）时先找 <c>Golden/new-layout/名称.png</c>，
/// 没有就与关闭模式共用 <c>Golden/名称.png</c>；更新（<c>AWAUI_UPDATE_GOLDEN=1</c>）时与关闭模式的图在容差内相同就不保存变体（并删掉过时的变体），
/// 不会覆盖关闭模式的图。
/// </summary>
static class GoldenVariants
{
    public const string NewLayoutDirectory = "new-layout";

    public static string PathFor(string dir, string name)
    {
        var basePath = Path.Combine(dir, name + ".png");
        if (!RenderPipeline.NewLayoutFromEnvironment) return basePath;
        var variant = Path.Combine(dir, NewLayoutDirectory, name + ".png");
        return File.Exists(variant) ? variant : basePath;
    }

    public static void Update(string dir, string name, Bitmap actual, int tolerance)
    {
        var basePath = Path.Combine(dir, name + ".png");
        if (!RenderPipeline.NewLayoutFromEnvironment)
        {
            Directory.CreateDirectory(dir);
            Imaging.PngCodec.Save(actual, basePath);
            return;
        }
        var variant = Path.Combine(dir, NewLayoutDirectory, name + ".png");
        bool same = false;
        if (File.Exists(basePath))
        {
            using var expected = Imaging.PngCodec.Load(basePath);
            same = expected.Size == actual.Size && MaxChannelDiffCount(expected, actual, tolerance) == 0;
        }
        if (same)
        {
            if (File.Exists(variant)) File.Delete(variant);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(variant)!);
        Imaging.PngCodec.Save(actual, variant);
    }

    static int MaxChannelDiffCount(Bitmap expected, Bitmap actual, int tolerance)
    {
        var e = expected.ToRgbaUnpremultiplied();
        var a = actual.ToRgbaUnpremultiplied();
        int bad = 0;
        for (int i = 0; i < e.Length; i++)
            if (Math.Abs(e[i] - a[i]) > tolerance) bad++;
        return bad;
    }
}

static class ColorAssert
{
    public static void Near(Color expected, Color actual, float tolerance = 0.02f)
    {
        bool ok = Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance
                  && Math.Abs(expected.B - actual.B) <= tolerance && Math.Abs(expected.A - actual.A) <= tolerance;
        Assert.True(ok, $"expected {expected}, actual {actual}");
    }
}

/// <summary>
/// 把帧 DisplayList 展开成「绝对坐标下的命令序列」：增量绘制把元素录成局部坐标的子列表，再以 Save / Translate / DrawDisplayList / Restore 合成，
/// 断言命令内容与顺序的测试用它看到与整帧平铺录制等价的序列。<see cref="DrawOp.Save"/> / <see cref="DrawOp.Restore"/> / <see cref="DrawOp.Translate"/>
/// / <see cref="DrawOp.DrawDisplayList"/> 被吸收，不回调。
/// </summary>
static class FrameWalker
{
    public delegate void Visit(DrawOp op, Point offset, ref Graphics.DisplayListReader reader);

    public static void Walk(DisplayList list, Visit visit) => Walk(list, new Point(0, 0), visit, 0);

    static void Walk(DisplayList list, Point origin, Visit visit, int depth)
    {
        if (depth > 256) throw new InvalidOperationException("DisplayList nesting too deep");
        var stack = new Stack<Point>();
        var offset = origin;
        var r = list.GetReader();
        while (r.MoveNext())
        {
            switch (r.Op)
            {
                case DrawOp.Save:
                    stack.Push(offset);
                    break;
                case DrawOp.Restore:
                    if (stack.Count > 0) offset = stack.Pop();
                    break;
                case DrawOp.Translate:
                {
                    var t = r.Read<Graphics.Commands.TranslateCmd>();
                    offset = new Point(offset.X + t.Dx, offset.Y + t.Dy);
                    break;
                }
                case DrawOp.DrawDisplayList:
                    Walk(r.GetResource<DisplayList>(r.Read<Graphics.Commands.DrawDisplayListCmd>().DisplayListRef), offset, visit, depth + 1);
                    break;
                default:
                    visit(r.Op, offset, ref r);
                    break;
            }
        }
    }

    /// <summary>展开后的操作码序列。</summary>
    public static List<DrawOp> Ops(DisplayList list)
    {
        var ops = new List<DrawOp>();
        Walk(list, (DrawOp op, Point _, ref Graphics.DisplayListReader _) => ops.Add(op));
        return ops;
    }

    public static Rect Offset(Rect r, Point o) => new(r.X + o.X, r.Y + o.Y, r.Width, r.Height);

    /// <summary>嵌套的 DisplayList 层数（含自身）。</summary>
    public static int Depth(DisplayList list)
    {
        int max = 0;
        var r = list.GetReader();
        while (r.MoveNext())
            if (r.Op == DrawOp.DrawDisplayList)
                max = Math.Max(max, Depth(r.GetResource<DisplayList>(r.Read<Graphics.Commands.DrawDisplayListCmd>().DisplayListRef)));
        return max + 1;
    }
}
