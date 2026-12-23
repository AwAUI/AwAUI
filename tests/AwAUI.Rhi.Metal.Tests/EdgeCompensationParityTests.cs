using AwAUI.Graphics;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>边缘补偿（issue #57）在 GPU 后端与软件后端一致，且掩码缓存按曲线区分。</summary>
public class EdgeCompensationParityTests
{
    /// <summary>圆头圆角描边（默认走着色器胶囊）、填充与不带胶囊条件的描边。</summary>
    static DisplayList Icon(Color ink, EdgeCompensation edges)
    {
        using var dc = new DrawingContext();
        var hand = new PathBuilder().MoveTo(new Point(12, 7.5f)).LineTo(new Point(12, 12.3f)).LineTo(new Point(15.1f, 14.1f)).ToPath();
        dc.StrokePath(VectorPath.FromEllipse(new Rect(3.8f, 3.8f, 16.4f, 16.4f)), ink, new Stroke(1.8f, StrokeCap.Round, StrokeJoin.Round), edges);
        dc.StrokePath(hand, ink, new Stroke(1.8f, StrokeCap.Round, StrokeJoin.Round), edges);
        dc.FillPath(VectorPath.FromEllipse(new Rect(2.3f, 2.1f, 3.4f, 3.4f)), ink, edges);
        return dc.Finish();
    }

    [MetalTheory]
    [InlineData("#4e5261", "#ebe1e9", EdgeCompensation.DarkOnLight, 1.0)]
    [InlineData("#4e5261", "#ebe1e9", EdgeCompensation.DarkOnLight, 1.5)]
    [InlineData("#e4e4e7", "#18181b", EdgeCompensation.LightOnDark, 1.5)]
    [InlineData("#4e5261", "#ebe1e9", EdgeCompensation.DarkOnLight, 2.0)]
    public void Gpu_matches_software(string ink, string background, EdgeCompensation edges, double scale)
    {
        var list = Icon(Color.Parse(ink), edges);
        var bg = Color.Parse(background);
        using var expected = MetalTestSupport.RenderSoftware(list, 24, 24, scale, bg);
        using var actual = MetalTestSupport.RenderGpu(list, 24, 24, scale, bg);
        var diff = ImageDiff.Compare(expected, actual);
        Assert.True(diff.MaxDiff <= 2, diff.ToString());
    }

    [MetalFact]
    public void Path_mask_cache_does_not_mix_curves()
    {
        // 同一几何依次用三种曲线画在同一个后端上：任何一次串用缓存掩码都会与软件后端差出几十级
        var ink = Color.Parse("#4e5261");
        var bg = Color.Parse("#ebe1e9");
        foreach (var edges in new[] { EdgeCompensation.None, EdgeCompensation.DarkOnLight, EdgeCompensation.LightOnDark, EdgeCompensation.DarkOnLight, EdgeCompensation.None })
        {
            using var dc = new DrawingContext();
            // 只填充：关闭补偿时的描边走胶囊着色器，不经过掩码缓存
            dc.FillPath(VectorPath.FromEllipse(new Rect(3.3f, 3.6f, 17f, 17f)), ink, edges);
            var list = dc.Finish();
            using var expected = MetalTestSupport.RenderSoftware(list, 24, 24, 1.5, bg);
            using var actual = MetalTestSupport.RenderGpu(list, 24, 24, 1.5, bg);
            var diff = ImageDiff.Compare(expected, actual);
            Assert.True(diff.MaxDiff <= 2, $"{edges}: {diff}");
        }
    }
}
