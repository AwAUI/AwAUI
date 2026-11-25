using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Text;

namespace AwAUI.RenderTests;

/// <summary>
/// 平移组合的精度（design/27 §9「遗留风险」的根治）：帧管线把对齐到设备像素的盒原点（逻辑坐标 k / 缩放）作为平移量录制，
/// 录制单元复用时按「合成平移 + 单元内反向平移 + 内容原点平移」组合，整树重建则只有一次平移。分数缩放下 k / 缩放 在二进制里
/// 不精确，按普通矩阵乘法累加的设备平移在末位上随组合方式不同，落在半像素 / 覆盖率舍入边界上的字形与装饰线就差一个设备像素
/// 或一级抗锯齿。渲染器把设备空间里实为整数的增量精确累加（<see cref="MatrixExtensions.PreTranslate"/>），段落在局部坐标中录制。
/// </summary>
public class TranslationPrecisionTests
{
    static readonly float[] Scales = { 1.25f, 1.5f, 1.75f, 3f / 2.2f };

    [Fact]
    public void Device_pixel_aligned_translations_accumulate_exactly_in_any_decomposition()
    {
        foreach (float s in Scales)
        {
            var root = Matrix3x2.CreateScale(s);
            int failures = 0;
            for (int k1 = -40; k1 < 300; k1 += 7)
            for (int k2 = 0; k2 < 300; k2 += 5)
            {
                const int d = 11;   // 内容原点相对单元原点的设备像素偏移
                float b1 = k1 / s, b2 = k2 / s, o1 = (k1 + d) / s, o2 = (k2 + d) / s;
                // 复用：在 b2 处合成按 b1 录制的单元（单元内先反向平移到局部原点，内容原点仍是录制时的 o1）
                var reused = root.PreTranslate(b2, b2).PreTranslate(-b1, -b1).PreTranslate(o1, o1);
                // 整树重建：直接平移到 o2
                var fresh = root.PreTranslate(o2, o2);
                if (reused.M31 != fresh.M31 || reused.M32 != fresh.M32 || fresh.M31 != k2 + d) failures++;
            }
            Assert.True(failures == 0, $"scale {s}: {failures} decompositions differ");
        }
    }

    [Fact]
    public void Fractional_translations_keep_plain_matrix_semantics()
    {
        // 设备空间增量不是整数（只差舍入误差以外）的平移与矩阵乘法逐位相同；有旋转时也一样
        var m = Matrix3x2.CreateScale(1.5f) * Matrix3x2.CreateTranslation(0.25f, 7);
        Assert.Equal(Matrix3x2.CreateTranslation(0.3f, 2.1f) * m, m.PreTranslate(0.3f, 2.1f));
        var r = Matrix3x2.CreateRotation(0.3f) * Matrix3x2.CreateTranslation(2, 3);
        Assert.Equal(Matrix3x2.CreateTranslation(2 / 1.5f, 1) * r, r.PreTranslate(2 / 1.5f, 1));
        // 小于 1/4096 设备像素的偏离视为舍入误差
        Assert.Equal(10f, Matrix3x2.Identity.PreTranslate(10.0001f, 0).M31);
        Assert.Equal(10.01f, Matrix3x2.Identity.PreTranslate(10.01f, 0).M31);
    }

    static TextLayout Decorated(float size)
    {
        var b = ParagraphScenes.Engine.CreateParagraphBuilder(new ParagraphStyle
        {
            TextStyle = new TextStyle { FontSize = size, Color = Color.Parse("#1b5e20"), Decoration = TextDecorationLine.Underline | TextDecorationLine.LineThrough },
        });
        b.AddText("Hxg ");
        b.PushStyle(new TextStyle { FontSize = size * 0.7f, Color = Color.Parse("#b71c1c"), BaselineShift = size * 0.33f, Decoration = TextDecorationLine.Underline });
        b.AddText("sup");
        b.Pop();
        var l = b.Build();
        l.Layout(float.PositiveInfinity);
        return l;
    }

    /// <summary>
    /// 段落在单元里按「合成平移 − 录制原点 + 段落原点」重放，与直接在新位置录制逐字节相同（字号与基线偏移都不是二进制精确的值）。
    /// </summary>
    [Fact]
    public void Paragraph_replayed_through_a_moved_unit_matches_a_direct_recording()
    {
        foreach (float s in new[] { 1.25f, 1.5f })
        foreach (float size in new[] { 13f, 14f, 14.3f })
        {
            var layout = Decorated(size);
            const int w = 90, h = 50, d = 7;
            var failures = new List<string>();
            for (int k1 = 0; k1 < 160; k1 += 3)       // 录制时的位置（设备像素）
            for (int k2 = 1; k2 < 40; k2 += 4)        // 复用时的位置
            {
                float b1 = k1 / s, b2 = k2 / s, o1 = (k1 + d) / s, o2 = (k2 + d) / s;
                var unit = new DrawingContext();
                unit.Translate(-b1, -b1);
                layout.Paint(unit, new Point(o1, o1));
                var unitList = unit.Finish();
                var reused = new DrawingContext();
                reused.Save();
                reused.Translate(b2, b2);
                reused.DrawDisplayList(unitList);
                reused.Restore();
                var direct = new DrawingContext();
                layout.Paint(direct, new Point(o2, o2));
                using var a = Golden.Render(reused.Finish(), w, h, s);
                using var b = Golden.Render(direct.Finish(), w, h, s);
                if (!a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied())) failures.Add($"{k1}->{k2}");
            }
            Assert.True(failures.Count == 0, $"scale {s} size {size}: " + string.Join(", ", failures));
        }
    }

    [Fact]
    public void Opaque_rect_fast_path_does_not_grow_by_rounding_error()
    {
        // 不透明纯色矩形的整像素快路径：只差浮点舍入误差的边（2.99999、9.00001）与恰好落在整像素上的边结果相同，
        // 不能按 RoundOut 多填一整行 / 列（与覆盖率路径给出的 0 / 1 覆盖一致）
        var paint = new Paint(Color.Parse("#3366cc"));
        using var exact = Golden.Render(new DrawingContext().Let(dc => dc.FillRect(new Rect(2, 3, 6, 4), paint)), 12, 10);
        using var near = Golden.Render(new DrawingContext().Let(dc => dc.FillRect(Rect.FromLTRB(1.99999f, 2.99999f, 8.00001f, 7.00001f), paint)), 12, 10);
        using var inner = Golden.Render(new DrawingContext().Let(dc => dc.FillRect(Rect.FromLTRB(2.00001f, 3.00001f, 7.99999f, 6.99999f), paint)), 12, 10);
        Assert.Equal(exact.ToRgbaUnpremultiplied(), near.ToRgbaUnpremultiplied());
        Assert.Equal(exact.ToRgbaUnpremultiplied(), inner.ToRgbaUnpremultiplied());
    }
}
