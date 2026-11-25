using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 分数缩放下有子盒的父盒整体平移时的录制单元复用（design/27 §9 第三批「剩余限制」）：卡片列表被上方的内容推动 1 个逻辑像素，
/// 列表、卡片与卡片内的子盒都只是平移。子盒相对父盒的偏移由两个对齐后的绝对坐标相减，分数缩放下末位随位置变化
/// （8 算成 7.999999）；设备像素偏移不变时这只是噪声（<c>RenderPipeline.SameDeviceOffset</c>），父单元平移复用、不重录，
/// 结果与整树重建逐位相同。设备像素偏移真的变了（小数内缩：子盒按绝对位置对齐）时父单元照旧重录，像素仍逐位相同。
/// </summary>
public class ParentUnitTranslationTests
{
    const int Cards = 6;
    const int Steps = 24;

    // 卡片的内缩、尺寸与间距在 1.25 / 1.5 倍下都是整数个设备像素（4 的倍数逻辑像素）：子盒相对卡片、卡片相对列表的设备像素偏移
    // 与位置无关。列表的位置本身是任意的（上方 .sp 每步增高 1px，1.25 倍下即 1.25 个设备像素）
    const string Css = "root { font-size: 10px; line-height: 12px; overflow: clip }"
        + " .list { padding: 8px; display: flex; flex-direction: column; gap: 4px }"
        + " .card { padding: 8px 12px; border-radius: 6px; background-color: #f4f4f5; box-shadow: 0 1px 2px rgba(0, 0, 0, 0.3) }"
        + " .title { height: 12px; color: #111111 }"
        + " .row { display: flex; gap: 4px; margin-top: 4px }"
        + " .badge { width: 20px; height: 8px; border-radius: 4px; background-image: linear-gradient(37deg, #ff0000, #0000ff) }"
        + " .bar { box-sizing: border-box; width: 36px; height: 8px; border: 1px dashed #3366cc }";

    // 小数内缩：1px 边框 + 内边距在 1.25 / 1.5 倍下不是整数个设备像素，子盒相对卡片的设备像素偏移随卡片位置变化
    const string FractionalCss = Css + " .card { border: 1px solid #a1a1aa; padding: 7px 11px }";

    static Node Build(int step, int stepPx = 1)
    {
        var cards = new NodeList();
        for (int i = 0; i < Cards; i++)
            cards.Add(new Div
            {
                Id = "card" + i, Class = "card",
                Children =
                [
                    new Div { Id = "title" + i, Class = "title", Children = ["card " + i] },
                    new Div { Id = "row" + i, Class = "row", Children = [new Div { Class = "badge" }, new Div { Class = "bar" }] },
                ],
            });
        return new Div
        {
            Id = "root",
            Children =
            [
                new Div { Id = "sp", Key = "sp", Style = $"height: {5 + step * stepPx}px" },
                new Div { Id = "list", Key = "list", Class = "list", Children = cards },
            ],
        };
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

    /// <summary>逐步移动列表，每步与整树重建比较像素；返回每步重录的元素 id。</summary>
    static List<(int Step, string Id)> Run(string css, float scale, int stepPx = 1)
    {
        var step = new State<int>(0);
        var h = new PipelineHarness(new Lambda { Render = () => Build(step.Value, stepPx) }, css, 160, 420, scale);
        h.Frame();
        var mismatches = new List<string>();
        var rerecorded = new List<(int, string)>();
        for (int i = 1; i < Steps; i++)
        {
            step.Value = i;
            h.Frame();
            foreach (var e in h.Pipeline.LastRecordedElements) rerecorded.Add((i, e.Id ?? "(anonymous)"));
            var fresh = new PipelineHarness(Build(i, stepPx), css, 160, 420, scale);
            using var a = h.Render();
            using var b = fresh.Render();
            if (FirstDifference(a, b) is { } d) mismatches.Add($"step {i}: {d}");
        }
        Assert.True(mismatches.Count == 0, $"scale {scale}: incremental replay differs from a fresh recording\n" + string.Join("\n", mismatches));
        return rerecorded;
    }

    [Theory]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(1f)]
    public void Card_list_moved_by_one_pixel_reuses_parent_units(float scale)
    {
        var rerecorded = Run(Css, scale);
        // 每步只有尺寸变了的 .sp 与（子元素 .list 的偏移变了的）根重录；列表、卡片与卡片内的子盒全部平移复用
        var unexpected = rerecorded.Where(r => r.Id is not ("root" or "sp")).Select(r => $"step {r.Step}: {r.Id}").ToList();
        Assert.True(unexpected.Count == 0, $"scale {scale}: moved parent units were re-recorded\n" + string.Join("\n", unexpected));
        Assert.Equal(2 * (Steps - 1), rerecorded.Count);
    }

    /// <summary>
    /// 小数内缩的卡片每步移动整数个设备像素（1.25 倍下 4px、1.5 倍下 2px）：子盒落在半像素上，对齐时的浮点末位不再随位置决定向上还是向下取整
    /// （<c>LayoutEngine.DevicePixel</c>），子盒与卡片整体平移同一个整数设备像素增量，卡片与列表全部平移复用。
    /// </summary>
    [Theory]
    [InlineData(1.25f, 4)]
    [InlineData(1.5f, 2)]
    [InlineData(1f, 1)]
    public void Fractional_insets_moved_by_whole_device_pixels_reuse_parent_units(float scale, int stepPx)
    {
        var rerecorded = Run(FractionalCss, scale, stepPx);
        var unexpected = rerecorded.Where(r => r.Id is not ("root" or "sp")).Select(r => $"step {r.Step}: {r.Id}").ToList();
        Assert.True(unexpected.Count == 0, $"scale {scale}: moved parent units were re-recorded\n" + string.Join("\n", unexpected));
        Assert.Equal(2 * (Steps - 1), rerecorded.Count);
    }

    /// <summary>
    /// 小数内缩的卡片每步移动 1px（1.25 / 1.5 个设备像素）：子盒按绝对位置对齐，它相对卡片的设备像素偏移、甚至对齐后的尺寸随卡片位置变化，
    /// 整树重建的结果本身就不同，卡片（以及尺寸变了的子盒）必须重录。只核对与整树重建逐位相同。
    /// </summary>
    [Theory]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    public void Fractional_insets_moved_by_fractional_device_pixels_match_a_fresh_recording(float scale) => Run(FractionalCss, scale);

    /// <summary>
    /// 卡片里有旋转的子盒：变换矩阵与变换之内的内容按绝对坐标录制，含有它们的单元（RenderBox.CacheAbsoluteContent）不把子盒偏移的末位噪声
    /// 当作平移，照旧重录；结果与整树重建逐位相同。
    /// </summary>
    [Theory]
    [InlineData(1.25f, 1)]
    [InlineData(1.5f, 1)]
    [InlineData(1.25f, 4)]
    [InlineData(1.5f, 2)]
    public void Cards_with_transformed_children_match_a_fresh_recording(float scale, int stepPx)
    {
        Run(Css + " .badge { transform: rotate(17deg) }", scale, stepPx);
        Run(FractionalCss + " .badge { transform: rotate(17deg) } .bar { filter: blur(1px) }", scale, stepPx);
    }
}
