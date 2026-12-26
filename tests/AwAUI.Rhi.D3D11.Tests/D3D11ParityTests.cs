using AwAUI.Graphics;
using AwAUI.RenderTests;
using Xunit.Abstractions;
using GpuScenes = AwAUI.Rhi.Metal.Tests.GpuScenes;

namespace AwAUI.Rhi.D3D11.Tests;

/// <summary>
/// GPU（Direct3D 11）与软件后端在黄金图像场景上的一致性（design/07 M2 验收：「软件与 GPU 输出差异在阈值内」）。
/// <para>
/// 容差与 <c>AwAUI.Rhi.Metal.Tests.GpuParityTests</c> 相同（预乘 RGBA8，逐像素取通道差的最大值）：
/// 通道差 &gt; 8 的像素不超过 0.3%，&gt; 24 的不超过 0.02%，&gt; 2 的不超过 3%，最大差不超过 64。
/// 2 以内是 GPU 与 CPU 的浮点舍入、8 位查找表与掩码量化；8 以内是抗锯齿边缘上的近似：解析圆角（像素中心的半平面覆盖率）与软件后端
/// 展平容差 0.05 px 的内接多边形、解析高斯阴影与软件的三次盒式模糊。
/// </para>
/// <para>
/// 已知且有意保留的差别（与 Metal 相同）：软件光栅器按像素累积有符号面积后再钳制到 1，描边连接处的自交会把描边内侧边缘的像素算得偏满；
/// GPU 的解析描边（外圈 − 内圈）给出几何上正确的覆盖率，只在这些像素上不同（ring-strokes 单独的容差）。
/// </para>
/// <para>
/// 每个场景的 GPU 输出都写到 tests/TestFiles/Output/GpuD3D11/&lt;目标框架&gt;，失败时（或设置 AWAUI_SAVE_DIFF=1 时）另存软件输出与差异图（红色 = 差值 × 8）。
/// </para>
/// </summary>
public class D3D11ParityTests
{
    readonly ITestOutputHelper _output;

    public D3D11ParityTests(ITestOutputHelper output) => _output = output;

    public readonly record struct Tolerance(int MaxDiff, double MaxOver8Percent, double MaxOver24Percent, double MaxOver2Percent);

    internal static readonly Tolerance Default = new(MaxDiff: 64, MaxOver8Percent: 0.3, MaxOver24Percent: 0.02, MaxOver2Percent: 3);

    /// <summary>圆角描边内侧：软件后端的过度覆盖（见类说明）。</summary>
    static readonly Tolerance RingStrokes = new(MaxDiff: 96, MaxOver8Percent: 1.0, MaxOver24Percent: 0.15, MaxOver2Percent: 3);

    /// <summary>
    /// 不抗锯齿：覆盖率按 0.5 取阈值，边界离像素中心不到约 0.05 px 时（软件的内接多边形与 GPU 的解析圆弧之差）会有个别像素整个翻转。
    /// </summary>
    static readonly Tolerance Aliased = new(MaxDiff: 255, MaxOver8Percent: 0.05, MaxOver24Percent: 0.05, MaxOver2Percent: 0.05);

    /// <summary>many-paths：GPU 解析圆与软件内接多边形圆的边缘覆盖率差（见 Metal GpuParityTests.ManyCircles）。</summary>
    static readonly Tolerance ManyCircles = new(MaxDiff: 64, MaxOver8Percent: 0.3, MaxOver24Percent: 0.02, MaxOver2Percent: 6);

    /// <summary>demo@2x：圆头圆角折线 Max 覆盖率在个别锐角顶点与软件绕数 2/3 自交叠的差异（见 Metal GpuParityTests.Demo2x，#257）。</summary>
    static readonly Tolerance Demo2x = new(MaxDiff: 80, MaxOver8Percent: 0.3, MaxOver24Percent: 0.02, MaxOver2Percent: 3);

    static Tolerance For(string id) =>
        id.StartsWith("gpu:ring-strokes", StringComparison.Ordinal) ? RingStrokes
        : id.StartsWith("gpu:aliased", StringComparison.Ordinal) ? Aliased
        : id == "gpu:many-paths" ? ManyCircles
        : id == "demo@2x" ? Demo2x
        : Default;

    public static IEnumerable<object[]> AllScenes()
    {
        foreach (var s in Scenes.All) yield return new object[] { "scene:" + s.Name };
        foreach (var s in TextScenes.All) yield return new object[] { "text:" + s.Name };
        foreach (var s in ParagraphScenes.All) yield return new object[] { "paragraph:" + s.Name };
        foreach (var s in GpuScenes.All) yield return new object[] { "gpu:" + s.Name };
        foreach (var s in ImageScenes.All) yield return new object[] { "image:" + s.Name };
        // 第九批：滤镜图层与背景滤镜（场景自带缩放，名字里的 @2x 属于场景名）
        foreach (var s in EffectScenes.All) yield return new object[] { "effects:" + s.Name };
        yield return new object[] { "image:image-sampling@2x" };
        yield return new object[] { "image:image-transforms@2x" };
        yield return new object[] { "gpu:ring-strokes@2x" };
        yield return new object[] { "gpu:nested-layers@2x" };
        yield return new object[] { "scene:shapes@2x" };
        yield return new object[] { "text:glyphs-paint@2x" };
        yield return new object[] { "demo" };
        yield return new object[] { "demo@2x" };
    }

    static (DisplayList List, int Width, int Height, double Scale) Build(string id)
    {
        if (id.StartsWith("effects:", StringComparison.Ordinal))
        {
            var e = EffectScenes.All.Single(x => x.Name == id.Substring("effects:".Length));
            var edc = new DrawingContext();
            e.Draw(edc);
            return (edc.Finish(), e.Width, e.Height, e.Scale);
        }
        double scale = id.EndsWith("@2x", StringComparison.Ordinal) ? 2 : 1;
        var name = scale == 2 ? id.Substring(0, id.Length - 3) : id;
        var dc = new DrawingContext();
        if (name == "demo")
        {
            var demo = new RenderDemo.DemoScene { Time = 0.7, Clicks = 5, Pointer = new Point(420, 300) };
            return (demo.Build(new Size(640, 440)), 640, 440, scale);
        }
        var colon = name.IndexOf(':');
        var kind = name.Substring(0, colon);
        var scene = name.Substring(colon + 1);
        var all = kind switch
        {
            "scene" => Scenes.All,
            "text" => TextScenes.All,
            "gpu" => GpuScenes.All,
            "image" => ImageScenes.All,
            _ => ParagraphScenes.All,
        };
        var s = all.Single(x => x.Name == scene);
        s.Draw(dc);
        return (dc.Finish(), s.Width, s.Height, scale);
    }

    [D3D11Theory]
    [MemberData(nameof(AllScenes))]
    public void Gpu_output_matches_software(string id)
    {
        var (list, w, h, scale) = Build(id);
        using var expected = D3D11TestSupport.RenderSoftware(list, w, h, scale);
        using var actual = D3D11TestSupport.RenderGpu(list, w, h, scale);
        var file = id.Replace(':', '-');
        D3D11TestSupport.Save(actual, file + ".gpu");
        var diff = ImageDiff.Compare(expected, actual);
        _output.WriteLine($"{id}: {diff}");
        var tol = For(id);
        bool ok = diff.MaxDiff <= tol.MaxDiff && diff.Over8Percent <= tol.MaxOver8Percent
                  && diff.Over24Percent <= tol.MaxOver24Percent && diff.Over2Percent <= tol.MaxOver2Percent;
        if (!ok || Environment.GetEnvironmentVariable("AWAUI_SAVE_DIFF") == "1")
        {
            D3D11TestSupport.Save(expected, file + ".software");
            diff.SaveDiff(file);
        }
        if (!ok)
        {
            Assert.Fail($"{id}: D3D11 output differs from software beyond tolerance ({diff}; tolerance {tol}). See {D3D11TestSupport.OutputDir}.");
        }
    }
}
