using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.RenderTests;

/// <summary>
/// 嵌套 <see cref="DisplayList"/> 与直接绘制在亚像素裁剪、紧贴边界、非均匀/小于 1 缩放、关闭抗锯齿、
/// 多重裁剪、多层嵌套及图层边界下的像素一致性回归测试（GitHub Issue #23）。
/// </summary>
public class NestedDisplayListClipTests
{
    static readonly Color IssueRed = Color.FromRgb(222, 36, 3);

    static byte[] RenderSoftware(DisplayList list, int width, int height, double scale = 1.0)
    {
        using var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(width, height), scale);
        target.Render(list, new RenderOptions(Color.White));
        return target.Bitmap.ToRgbaUnpremultiplied();
    }

    static void AssertNestedMatchesDirect(
        int width,
        int height,
        double scale,
        Action<DrawingContext> recordOuterPrefix,
        Action<DrawingContext> recordInner,
        Action<byte[]>? verifyPixels = null)
    {
        var directDc = new DrawingContext();
        recordOuterPrefix(directDc);
        recordInner(directDc);
        var directPixels = RenderSoftware(directDc.Finish(), width, height, scale);

        var childDc = new DrawingContext();
        recordInner(childDc);
        var child = childDc.Finish();

        var nestedDc = new DrawingContext();
        recordOuterPrefix(nestedDc);
        nestedDc.DrawDisplayList(child);
        var nestedPixels = RenderSoftware(nestedDc.Finish(), width, height, scale);

        Assert.Equal(directPixels, nestedPixels);
        verifyPixels?.Invoke(nestedPixels);
    }

    static string PixelHex(byte[] rgba, int width, int x, int y)
    {
        int o = (y * width + x) * 4;
        return $"#{rgba[o]:x2}{rgba[o + 1]:x2}{rgba[o + 2]:x2}{rgba[o + 3]:x2}";
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(4f)]
    public void Issue23_repro_nested_display_list_matches_direct_draw(float left)
    {
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 1.0,
            dc => dc.ClipRect(new Rect(left, 0, 12 - left, 8)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5.4f, 8));
                dc.FillRect(new Rect(5.45f, 1, 4, 4), IssueRed);
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.Equal("#f8cfc8ff", PixelHex(pixels, 12, 5, y));
                Assert.Equal("#ffffffff", PixelHex(pixels, 12, 5, 0));
                Assert.Equal("#ffffffff", PixelHex(pixels, 12, 4, 2));
                Assert.Equal("#ffffffff", PixelHex(pixels, 12, 6, 2));
            });
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(4f)]
    public void Exact_touch_subpixel_edge_matches_direct_draw(float left)
    {
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 1.0,
            dc => dc.ClipRect(new Rect(left, 0, 12 - left, 8)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5.5f, 8));
                dc.FillRect(new Rect(5.5f, 1, 4, 4), IssueRed);
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.NotEqual("#ffffffff", PixelHex(pixels, 12, 5, y));
            });
    }

    [Fact]
    public void Exact_touch_integer_edge_under_fractional_translate_and_sub_unit_scale_matches_direct_draw()
    {
        // 局部坐标下 clip [0,5] 与 fill [5,9] 恰好整像素相接，但在外层亚像素平移下于 x=5 产生共同覆盖
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 1.0,
            dc =>
            {
                dc.ClipRect(new Rect(4, 0, 8, 8));
                dc.Translate(0.3f, 0);
            },
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5, 8));
                dc.FillRect(new Rect(5, 1, 4, 4), IssueRed);
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.NotEqual("#ffffffff", PixelHex(pixels, 12, 5, y));
            });

        // 局部坐标整像素相接，但在 scale = 0.5 下落到 x=2.5 并在像素 x=2 产生共同覆盖
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 0.5,
            dc => dc.ClipRect(new Rect(4, 0, 20, 16)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5, 16));
                dc.FillRect(new Rect(5, 2, 8, 8), IssueRed);
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.NotEqual("#ffffffff", PixelHex(pixels, 12, 2, y));
            });
    }

    [Fact]
    public void Non_empty_child_with_subpixel_clipped_sibling_matches_direct_draw()
    {
        // 子列表本身非空（左侧 [0,2] 有可见蓝色矩形），右侧另有一条与内层 clip 浮点不相交但 AA 相交的红色矩形；
        // 外层裁剪 [4,12) 排除了左侧蓝色矩形，不能因此剔除整个子列表。
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 1.0,
            dc => dc.ClipRect(new Rect(4, 0, 8, 8)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5.4f, 8));
                dc.FillRect(new Rect(0, 1, 2, 4), Color.FromRgb(0, 0, 255));
                dc.FillRect(new Rect(5.45f, 1, 4, 4), IssueRed);
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.Equal("#f8cfc8ff", PixelHex(pixels, 12, 5, y));
            });
    }

    [Theory]
    [InlineData(0.5, 10.4f, 11.6f, 10f)]   // 局部间距 1.2 > 1.0，但 scale=0.5 下设备坐标 [0,5.2] 与 [5.8,9.8] 同落像素 x=5
    [InlineData(0.1, 52f, 57f, 50f)]       // 局部间距 5.0，但 scale=0.1 下设备坐标 [0,5.2] 与 [5.7,9.7] 同落像素 x=5
    public void Sub_unit_scale_large_local_gap_matches_direct_draw(double scale, float clipRight, float fillLeft, float outerLeft)
    {
        float invScale = (float)(1.0 / scale);
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: scale,
            dc => dc.ClipRect(new Rect(outerLeft, 0, 12 * invScale - outerLeft, 8 * invScale)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, clipRight, 8 * invScale));
                dc.FillRect(new Rect(fillLeft, 1 * invScale, 4 * invScale, 4 * invScale), IssueRed);
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.NotEqual("#ffffffff", PixelHex(pixels, 12, 5, y));
            });
    }

    [Fact]
    public void AntiAlias_false_combinations_match_direct_draw()
    {
        // AA 裁剪 [0, 5.4] + 非 AA 填充 [5.45, 9.45]（Round(5.45)=5，像素 x=5 有效覆盖 0.4）
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 1.0,
            dc => dc.ClipRect(new Rect(4, 0, 8, 8)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5.4f, 8), antiAlias: true);
                dc.FillRect(new Rect(5.45f, 1, 4, 4), new Paint(IssueRed, antiAlias: false));
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.NotEqual("#ffffffff", PixelHex(pixels, 12, 5, y));
            });

        // 非 AA 裁剪 [0, 5.6]（Round(5.6)=6，像素 x=5 全覆盖）+ AA 填充 [5.65, 9.65]（像素 x=5 覆盖 0.35）
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 1.0,
            dc => dc.ClipRect(new Rect(4, 0, 8, 8)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5.6f, 8), antiAlias: false);
                dc.FillRect(new Rect(5.65f, 1, 4, 4), new Paint(IssueRed, antiAlias: true));
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.NotEqual("#ffffffff", PixelHex(pixels, 12, 5, y));
            });

        // 两者均关闭抗锯齿
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 1.0,
            dc => dc.ClipRect(new Rect(4, 0, 8, 8)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5.4f, 8), antiAlias: false);
                dc.FillRect(new Rect(5.45f, 1, 4, 4), new Paint(IssueRed, antiAlias: false));
            });
    }

    [Fact]
    public void Double_subpixel_clip_matches_direct_draw()
    {
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 1.0,
            dc => dc.ClipRect(new Rect(4, 0, 8, 8)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5.4f, 8));
                dc.ClipRect(new Rect(5.42f, 0, 4, 8));
                dc.FillRect(new Rect(5.45f, 1, 4, 4), IssueRed);
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.NotEqual("#ffffffff", PixelHex(pixels, 12, 5, y));
            });
    }

    [Fact]
    public void Multi_level_nested_display_lists_with_subpixel_clips_match_direct_draw()
    {
        var directDc = new DrawingContext();
        directDc.ClipRect(new Rect(4, 0, 8, 8));
        directDc.ClipRect(new Rect(5.48f, 0, 6, 8));
        directDc.ClipRect(new Rect(0, 0, 5.4f, 8));
        directDc.FillRect(new Rect(5.45f, 1, 4, 4), IssueRed);
        var directPixels = RenderSoftware(directDc.Finish(), 12, 8);

        var innerDc = new DrawingContext();
        innerDc.ClipRect(new Rect(0, 0, 5.4f, 8));
        innerDc.FillRect(new Rect(5.45f, 1, 4, 4), IssueRed);
        var inner = innerDc.Finish();

        var middleDc = new DrawingContext();
        middleDc.ClipRect(new Rect(5.48f, 0, 6, 8));
        middleDc.DrawDisplayList(inner);
        var middle = middleDc.Finish();

        var outerDc = new DrawingContext();
        outerDc.ClipRect(new Rect(4, 0, 8, 8));
        outerDc.DrawDisplayList(middle);
        var nestedPixels = RenderSoftware(outerDc.Finish(), 12, 8);

        Assert.Equal(directPixels, nestedPixels);
        for (int y = 1; y <= 4; y++)
            Assert.NotEqual("#ffffffff", PixelHex(nestedPixels, 12, 5, y));
    }

    [Fact]
    public void PushLayer_and_filter_layer_with_subpixel_clip_match_direct_draw()
    {
        // 普通隔离图层 + 亚像素裁剪/Bounds
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 1.0,
            dc => dc.ClipRect(new Rect(4, 0, 8, 8)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5.4f, 8));
                dc.PushLayer(new LayerOptions(0.8f, BlendMode.SrcOver, new Rect(5.45f, 1, 4, 4)));
                dc.FillRect(new Rect(5.45f, 1, 4, 4), IssueRed);
                dc.PopLayer();
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.NotEqual("#ffffffff", PixelHex(pixels, 12, 5, y));
            });

        // 滤镜图层（外层亚像素裁剪）
        AssertNestedMatchesDirect(
            width: 12,
            height: 8,
            scale: 1.0,
            dc => dc.ClipRect(new Rect(4, 0, 8, 8)),
            dc =>
            {
                dc.ClipRect(new Rect(0, 0, 5.4f, 8));
                dc.PushLayer(new LayerOptions(1f, BlendMode.SrcOver, new Rect(5.45f, 1, 4, 4), new Filter(FilterOperation.Grayscale(1))));
                dc.FillRect(new Rect(5.45f, 1, 4, 4), IssueRed);
                dc.PopLayer();
            },
            pixels =>
            {
                for (int y = 1; y <= 4; y++)
                    Assert.NotEqual("#ffffffff", PixelHex(pixels, 12, 5, y));
            });
    }

    [Fact]
    public void Empty_bounds_child_is_culled_by_raster_context_even_at_origin()
    {
        // 子列表不含任何绘制（Bounds == Rect.Empty），即便在原点 (0,0) 也应被 IntersectsChildBounds 剔除而不展开重放。
        var childDc = new DrawingContext();
        for (int i = 0; i < 10; i++)
            childDc.Annotate(i);
        var child = childDc.Finish();
        Assert.False(child.IsEmpty);
        Assert.True(child.Bounds.IsEmpty);

        var rootDc = new DrawingContext();
        rootDc.DrawDisplayList(child);
        var root = rootDc.Finish();

        var ctx = new RasterContext();
        using var bmp = new Bitmap(new PixelSize(12, 8));
        ctx.Render(root, bmp, 1.0, new RenderOptions(Color.White));
        // 仅执行根列表的 1 条 DrawDisplayList 命令，子列表的 10 条 Annotate 已被剔除
        Assert.Equal(1, ctx.LastFrameCommands);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(4f)]
    public void Gpu_frame_recorder_preserves_issue23_child_and_culls_empty_bounds_child(float left)
    {
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, new GpuCapabilities(4096, false));
        var graph = new FrameGraph();
        var target = new PixelRect(0, 0, 12, 8);

        var childDc = new DrawingContext();
        childDc.ClipRect(new Rect(0, 0, 5.4f, 8));
        childDc.FillRect(new Rect(5.45f, 1, 4, 4), IssueRed);
        var child = childDc.Finish();

        var outerDc = new DrawingContext();
        outerDc.ClipRect(new Rect(left, 0, 12 - left, 8));
        outerDc.DrawDisplayList(child);

        recorder.Record(outerDc.Finish(), graph, target, target, 1.0, frame: 1, clear: null);
        Assert.True(graph.InstanceCount > 0, $"left={left}: expected GPU instance for subpixel-clipped nested DisplayList.");

        // 真正空包围盒的子列表（即便在原点且含大量命令，如空 clip 包裹的命令）应被剔除，不产生任何实例。
        var emptyClipChildDc = new DrawingContext();
        emptyClipChildDc.ClipRect(new Rect(0, 0, 0, 8));
        emptyClipChildDc.FillRect(new Rect(0, 0, 10, 10), IssueRed);
        var emptyClipChild = emptyClipChildDc.Finish();
        Assert.True(emptyClipChild.Bounds.IsEmpty);

        var rootEmptyDc = new DrawingContext();
        rootEmptyDc.DrawDisplayList(emptyClipChild);

        recorder.Record(rootEmptyDc.Finish(), graph, target, target, 1.0, frame: 2, clear: null);
        Assert.Equal(0, graph.InstanceCount);
    }
}
