using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Graphics;
using AwAUI.RenderTests;
using AwAUI.Rhi.Metal.Tests;
using Xunit.Abstractions;

namespace AwAUI.Rhi.Vulkan.Tests;

/// <summary>
/// GPU（Vulkan）与软件后端在全部黄金图像场景上的逐像素一致性验收（与 AwAUI.Rhi.Metal.Tests/GpuParityTests 完全同一套标准与容差）。
/// 覆盖基础几何、文字、段落、圆角/阴影/渐变/混合模式、位图采样、滤镜图层与背景滤镜、@2x 高分屏与 Demo 场景。
/// </summary>
public class VulkanParityTests
{
    readonly ITestOutputHelper _output;

    public VulkanParityTests(ITestOutputHelper output) => _output = output;

    public readonly record struct Tolerance(int MaxDiff, double MaxOver8Percent, double MaxOver24Percent, double MaxOver2Percent);

    internal static readonly Tolerance Default = new(MaxDiff: 64, MaxOver8Percent: 0.3, MaxOver24Percent: 0.02, MaxOver2Percent: 3);
    static readonly Tolerance RingStrokes = new(MaxDiff: 96, MaxOver8Percent: 1.0, MaxOver24Percent: 0.15, MaxOver2Percent: 3);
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

    [VulkanTheory]
    [MemberData(nameof(AllScenes))]
    public void Vulkan_output_matches_software(string id)
    {
        var (list, w, h, scale) = Build(id);
        using var expected = VulkanTestSupport.RenderSoftware(list, w, h, scale);
        using var actual = VulkanTestSupport.RenderGpu(list, w, h, scale);
        var file = id.Replace(':', '-');
        var diff = VulkanImageDiff.Compare(expected, actual);
        _output.WriteLine($"{id}: {diff}");
        var tol = For(id);
        bool ok = diff.MaxDiff <= tol.MaxDiff && diff.Over8Percent <= tol.MaxOver8Percent
                  && diff.Over24Percent <= tol.MaxOver24Percent && diff.Over2Percent <= tol.MaxOver2Percent;
        if (!ok || Environment.GetEnvironmentVariable("AWAUI_SAVE_DIFF") == "1")
        {
            VulkanTestSupport.Save(actual, file + ".vulkan");
            VulkanTestSupport.Save(expected, file + ".software");
            diff.SaveDiff(file);
        }
        if (!ok)
        {
            Assert.Fail($"{id}: Vulkan output differs from software beyond tolerance ({diff}; tolerance {tol}). See {VulkanTestSupport.OutputDir}.");
        }
    }
}
