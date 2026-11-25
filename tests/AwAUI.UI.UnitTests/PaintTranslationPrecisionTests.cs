using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 录制单元平移复用的坐标精度（design/27 §9「遗留风险」的根治）：同一元素经由不同的单元结构 / 平移组合录制与重放，
/// 设备坐标逐位相同。分数缩放（1.25、1.5）下对齐到设备像素的盒原点是 k / 缩放，在二进制里不精确：
/// 旧做法在单元里按绝对坐标录制（「盒原点 + 局部偏移」先在逻辑坐标里求和），复用时再按「合成平移 − 录制时的原点」组合，
/// 与整树重建在浮点末位上不同，落在半像素 / 覆盖率舍入边界上的字形与装饰线差一个设备像素或一级抗锯齿。
/// 现在段落在局部坐标中录制（<c>TextLayout.Paint</c>），渲染器把设备空间里实为整数的平移增量精确累加（<c>MatrixExtensions.PreTranslate</c>）。
/// </summary>
public class PaintTranslationPrecisionTests
{
    const int Steps = 48;

    // 行内文字的字号与偏移都不是二进制精确的值（14px：上升 11.2、装饰线 0.7；上标偏移、奇数尺寸的行内块）
    static string Css()
    {
        var sb = new System.Text.StringBuilder("root { font-size: 10px; line-height: 10px; overflow: clip }"
            + " .bg { background-color: #eeeeee } .w { padding: 1px 3px }"
            + " .t { font-size: 14px; color: #00aa00; text-decoration: underline line-through }"
            + " .u { text-decoration: underline } .ib { display: inline-block; width: 7px; height: 5px; background-color: #3366ff; vertical-align: super }");
        for (int i = 0; i < Steps; i++) sb.Append(" .h").Append(i).Append(" { height: ").Append(81 + 2 * i).Append("px }");
        return sb.ToString();
    }

    /// <summary>被移动的内容：嵌套的盒（各自是录制单元）、段落文字与装饰线、行内块。</summary>
    static Node Build(int step) => new Div
    {
        Children =
        [
            new Div { Key = "spacer", Class = "h" + step },
            new Div
            {
                Key = "outer", Class = "w",
                Children =
                [
                    new Div { Key = "box", Class = "bg u", Children = ["ab ", new Span("cd") { Class = "t" }, " e"] },
                    new Div { Key = "inline", Class = "u", Children = ["x", new Div { Class = "ib" }, new Span("yz") { Class = "t" }] },
                ],
            },
        ],
    };

    [Theory]
    [InlineData(1.5f)]
    [InlineData(1.25f)]
    [InlineData(1f)]
    public void Units_moved_by_layout_replay_bitwise_like_a_fresh_recording(float scale)
    {
        string css = Css();
        var step = new State<int>(0);
        var h = new PipelineHarness(new Lambda { Render = () => Build(step.Value) }, css, 120, 240, scale, inlineFormatting: true);
        var mismatches = new List<string>();
        int reusedSteps = 0;
        for (int i = 1; i < Steps; i++)
        {
            step.Value = i * 17 % Steps;
            h.Frame();
            // 盒内容未变、只是位置变了：增量路径平移复用录制单元（局部绘制几何与位置无关，见 BoxLocalPaintTests）
            if (h.Pipeline.LastTimings.ReusedElements > 0) reusedSteps++;
            var fresh = new PipelineHarness(Build(step.Value), css, 120, 240, scale, inlineFormatting: true);
            using var a = h.Render();
            using var b = fresh.Render();
            var pa = a.ToRgbaUnpremultiplied();
            var pb = b.ToRgbaUnpremultiplied();
            if (!pa.AsSpan().SequenceEqual(pb))
            {
                int first = 0;
                while (pa[first] == pb[first]) first++;
                int w = a.Width;
                mismatches.Add($"step {i}: first differing pixel ({first / 4 % w},{first / 4 / w}) {pa[first & ~3]},{pa[(first & ~3) + 1]},{pa[(first & ~3) + 2]}"
                               + $" vs {pb[first & ~3]},{pb[(first & ~3) + 1]},{pb[(first & ~3) + 2]}");
            }
        }
        // 子盒按绝对位置对齐，小数内缩（.w 的 1px 3px 内边距在 1.25 / 1.5 倍下）使子盒相对父盒的偏移随位置变化，部分父单元仍会重录；
        // 2px 的步长保证部分步骤确实走了平移复用
        Assert.True(reusedSteps > 0, $"scale {scale}: no step reused a recorded unit");
        Assert.True(mismatches.Count == 0, $"scale {scale} (reused in {reusedSteps} steps): incremental replay differs from a fresh recording\n" + string.Join("\n", mismatches));
    }

    /// <summary>
    /// 整帧（不分单元）录制与增量录制得到同样的像素：前者把每个段落直接录在帧里，后者录在按元素原点平移的子列表里，
    /// 两条路径的平移组合不同。
    /// </summary>
    [Theory]
    [InlineData(1.5f)]
    [InlineData(1.25f)]
    public void Flat_and_unit_recordings_match_at_fractional_scales(float scale)
    {
        string css = Css();
        for (int i = 0; i < Steps; i += 3)
        {
            var inc = new PipelineHarness(Build(i), css, 120, 240, scale, inlineFormatting: true);
            var flat = new PipelineHarness(Build(i), css, 120, 240, scale, inlineFormatting: true);
            flat.Pipeline.IncrementalPaint = false;
            flat.Frame();
            using var a = inc.Render();
            using var b = flat.Render();
            Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()), $"scale {scale} step {i}");
        }
    }
}
