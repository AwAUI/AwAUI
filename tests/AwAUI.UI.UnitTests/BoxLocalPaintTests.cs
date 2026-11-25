using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 盒装饰在盒局部坐标中录制（<c>BoxPainter</c>、行内盒装饰、折叠边框格线、圆角溢出裁剪、输入框的选区与插入点、
/// 替换内容、列表标记的圆点）：
/// 分数缩放（1.25、1.5）下渐变、虚线 / 点线、圆角、outline-offset、阴影、色带边框等非整数几何在元素只是移动之后，
/// 增量路径平移复用录制单元的结果与整树重建、与整帧（不分单元）录制逐位相同；而且局部绘制几何（<c>PaintGeometry</c>）
/// 与位置无关，移动 1px 的盒不重录。
/// </summary>
public class BoxLocalPaintTests
{
    const int Steps = 20;

    sealed class Tag : ElementNode
    {
        readonly string _tag;

        public Tag(string tag, string? id = null, string? cls = null, params Node[] children)
        {
            _tag = tag;
            Id = id;
            Class = cls;
            foreach (var c in children) Children.Add(c);
        }

        protected internal override Element CreateElement() => new Element(_tag);
    }

    // 子盒都是 40×24 的边框盒（border-box）：在 1、1.25、1.5 倍下都是整数个设备像素，移动后对齐尺寸不变。
    // 内边距、边框、轮廓偏移、圆角与渐变角度都有意取在设备像素上不精确的值（1.5 倍下 3px 内边距 = 4.5 个设备像素）。
    static string Css()
    {
        var sb = new System.Text.StringBuilder("root { font-size: 10px; line-height: 12px; overflow: clip }"
            + " .mv { display: flex; flex-wrap: wrap; gap: 7px; width: 186px }"
            + " .mv > * { box-sizing: border-box; width: 40px; height: 24px }"
            + " .grad { background-image: linear-gradient(37deg, #ff0000, #0000ff); border-radius: 5px }"
            + " .dash { border: 3px dashed #3333cc; padding: 3px }"
            + " .dot { border: 2px dotted #008800; border-radius: 7px }"
            + " .ol { outline: 3px dashed #cc6600; outline-offset: 1.5px; border-radius: 4px; background-color: #eeeeee }"
            + " .ols { outline: 2px solid #aa00aa; outline-offset: 1px; border-radius: 6px }"
            + " .sh { box-shadow: 1px 2px 3px rgba(0, 0, 0, 0.5); background-color: rgba(0, 128, 255, 0.4) }"
            + " .pad { padding: 3px 5%; border: 1px solid #555555; background-image: linear-gradient(to bottom, #ffee00, #00ccaa); background-clip: content-box }"
            + " .dbl { border: 5px double #008800 } .grv { border: 4px groove #888888; border-radius: 6px }"
            + " .sides { border-style: solid; border-width: 3px 5px; border-color: #ef4444 #22c55e #3b82f6 #eab308 }"
            + " .clip { overflow: hidden; border-radius: 9px; background-color: #ddeeff }"
            + " .clip > div { width: 60px; height: 32px; background-color: #ff8800 }"
            + " .txt { padding: 2.5px 3px; color: #222222; background-color: #f0f0f0 }"
            + " .ideco { padding: 1px 2px; border: 1px dashed #aa00aa; background-image: linear-gradient(to right, #ffcccc, #ccccff);"
            + "   outline: 1px dotted #00aaaa; outline-offset: 1px; border-radius: 2px }"
            + " .in { padding: 3px; border: 1px solid #777777; font-size: 9px }"
            + " .svg { padding: 1.5px 2px; border-radius: 6px; object-fit: contain; color: #116633; background-color: #fff8e0 }"
            // 有子盒的盒用整数设备像素的内缩：子盒按绝对位置对齐（相邻盒无缝），小数内缩下子盒相对父盒的偏移随位置变化，父盒要重录（子盒仍复用）
            + " .li { display: list-item; list-style: disc inside; padding-left: 4px; font-size: 9px }"
            + " table { border-collapse: collapse } td { padding: 0; width: 7px; height: 5px; border: 3px dashed #0055aa }"
            + " .tb { width: auto !important; height: auto !important }"
            // 绘制缺口（PaintGapsTests）：渐变边框图像（round 铺放 + outset）、锥形渐变、重复锥形渐变、background-clip: text、圆角上分边的虚线 / 点线
            + " .bimg { border: 3px solid #000000; border-image: linear-gradient(37deg, #ff0000, #00aa00, #0000ff) 30% / 3.5px / 1.5px round }"
            + " .conic { background-image: conic-gradient(from 33deg at 37% 61%, #ff0000, #ffcc00 30%, #0000ff); border-radius: 5px }"
            + " .rconic { background-image: repeating-conic-gradient(from 10deg, #222222 0 7%, #eeeeee 0 13%) }"
            + " .clipt { padding: 1.5px 2px; background-image: linear-gradient(37deg, #ff0000, #0000ff); background-clip: text; color: transparent }"
            + " .rdash { border-style: dashed dotted; border-width: 3px 2px; border-color: #cc0000 #0000cc; border-radius: 7px }");
        // 基础外边距让轮廓与阴影在任何位置都完全落在视口内（录制时没有剔除任何内容，复用不受剔除矩形的影响）
        for (int i = 0; i < Steps; i++) sb.Append(" .p").Append(i).Append(" { margin-top: ").Append(12 + i).Append("px; margin-left: ").Append(12 + i).Append("px }");
        return sb.ToString();
    }

    /// <summary>非平凡几何的盒（各自是录制单元），按 step 整体平移 step 个逻辑像素。</summary>
    static readonly string[] Decorated = ["grad", "dash", "dot", "ol", "ols", "sh", "pad", "dbl", "grv", "sides", "clip", "txt", "para", "svg", "li",
        "bimg", "conic", "rconic", "clipt", "rdash"];

    const string SvgSource = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 7'><circle cx='5' cy='3.5' r='3.3' fill='currentColor'/></svg>";
    static readonly AwAUI.Svg.SvgDocument SvgDoc = AwAUI.Svg.SvgDocument.Parse(SvgSource);

    static Node Build(int step)
    {
        var children = new NodeList();
        foreach (var c in Decorated)
        {
            if (c == "clip") children.Add(new Div { Id = c, Class = c, Children = [new Div()] });
            else if (c is "txt" or "clipt") children.Add(new Text("ab") { Id = c, Class = c });
            else if (c == "para") children.Add(new Div { Id = c, Children = ["x", new Span("dc") { Class = "ideco" }, "y"] });
            else if (c == "svg") children.Add(new AwAUI.UI.Svg(SvgDoc) { Id = c, Class = c });
            else if (c == "li") children.Add(new Div { Id = c, Class = c, Children = ["li"] });
            else children.Add(new Div { Id = c, Class = c });
        }
        children.Add(new Input { Id = "in", Class = "in", Value = "hello world" });
        children.Add(new Tag("table", "tb", "tb", new Tag("tr", null, null, new Tag("td"), new Tag("td")), new Tag("tr", null, null, new Tag("td"), new Tag("td"))));
        return new Div { Children = [new Div { Key = "mv", Class = "mv p" + step, Children = children }] };
    }

    static PipelineHarness Harness(int step, float scale, State<int>? live = null)
    {
        Node node = live is null ? Build(step) : new Lambda { Render = () => Build(live.Value) };
        var h = new PipelineHarness(node, Css(), 280, 240, scale, deferMount: true, inlineFormatting: true);
        h.Pipeline.TableLayoutEnabled = true;
        h.MountNow();
        h.Frame();
        // 输入框获得焦点并选中一段（选区高亮与 ::selection 都在段落局部坐标中录制）
        var input = (InputElement)h.El("in");
        input.Focus();
        input.SetSelectionRange(2, 7);
        h.Frame();
        return h;
    }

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

    [Theory]
    [InlineData(1.5f)]
    [InlineData(1.25f)]
    [InlineData(1f)]
    public void Moved_decorations_are_reused_and_replay_bitwise_like_a_fresh_recording(float scale)
    {
        var step = new State<int>(0);
        var h = Harness(0, scale, step);
        var mismatches = new List<string>();
        var rerecorded = new List<string>();
        for (int i = 1; i < Steps; i++)
        {
            // 每步平移 1 到若干个逻辑像素（含 ±1）：分数缩放下对齐后的原点与未对齐位置之差逐步变化
            step.Value = i * 7 % Steps;
            h.Frame();
            var recorded = h.Pipeline.LastRecordedElements.Select(e => e.Id).ToHashSet();
            // 列表项有子盒（匿名段落、标记）：子盒相对父盒的偏移由两个绝对坐标相减得到，有末位噪声；设备像素偏移不变时只是噪声，
            // 父单元同样平移复用（RenderPipeline.SameDeviceOffset，见 ParentUnitTranslationTests）
            foreach (var id in Decorated.Append("in"))
                if (recorded.Contains(id)) rerecorded.Add($"step {i} (offset {step.Value}): {id}");
            var fresh = Harness(step.Value, scale);
            using var a = h.Render();
            using var b = fresh.Render();
            if (FirstDifference(a, b) is { } d) mismatches.Add($"step {i} (offset {step.Value}): {d}");
        }
        Assert.True(mismatches.Count == 0, $"scale {scale}: incremental replay differs from a fresh recording\n" + string.Join("\n", mismatches));
        // 局部绘制几何与位置无关：只是移动了的盒平移复用，不重录
        Assert.True(rerecorded.Count == 0, $"scale {scale}: moved boxes were re-recorded\n" + string.Join("\n", rerecorded));
    }

    /// <summary>整帧（不分单元）录制与增量录制逐位相同：前者把装饰直接录在帧里，后者录在按元素原点平移的子列表里。</summary>
    [Theory]
    [InlineData(1.5f)]
    [InlineData(1.25f)]
    public void Flat_and_unit_recordings_of_decorations_match(float scale)
    {
        for (int i = 0; i < Steps; i += 3)
        {
            var inc = Harness(i, scale);
            var flat = Harness(i, scale);
            flat.Pipeline.IncrementalPaint = false;
            flat.Frame();
            using var a = inc.Render();
            using var b = flat.Render();
            Assert.True(FirstDifference(a, b) is null, $"scale {scale} offset {i}: {FirstDifference(a, b)}");
        }
    }

    /// <summary>
    /// 只由对齐设备像素的不透明纯色矩形组成的装饰不平移（省掉 Save / Translate / Restore）；其余装饰平移到盒原点、在局部坐标中录制。
    /// </summary>
    [Fact]
    public void Only_non_trivial_decorations_are_translated_to_the_box_origin()
    {
        const string css = "root { overflow: clip } .a { margin: 5px; width: 30px; height: 20px; background-color: #ff0000; border: 2px solid #000000 }"
                           + " .b { margin: 5px; width: 30px; height: 20px; background-image: linear-gradient(#ff0000, #0000ff) }";
        static int Translates(PipelineHarness h, string id)
        {
            // 叶子盒的单元列表没有嵌套列表：直接数顶层的平移命令
            var r = RenderBox.Get(h.El(id)).Cache!.GetReader();
            int n = 0;
            while (r.MoveNext())
                if (r.Op == DrawOp.Translate) n++;
            return n;
        }
        var h = new PipelineHarness(new Div { Children = [new Div { Id = "a", Class = "a" }, new Div { Id = "b", Class = "b" }] }, css, 100, 80, 1.5f);
        h.Frame();
        // 单元自身的反向平移（局部原点）一条；平凡的装饰不再平移，渐变平移到盒原点一条
        Assert.Equal(1, Translates(h, "a"));
        Assert.Equal(2, Translates(h, "b"));
    }
}
