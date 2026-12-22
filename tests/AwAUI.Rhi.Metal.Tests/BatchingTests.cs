using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Raster;
using AwAUI.RenderTests;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>DisplayList → 实例与批次（不需要 GPU：图集与查找表只用作批次键）。</summary>
public class BatchingTests
{
    sealed class Recording
    {
        public readonly FrameGraph Graph = new();
        public readonly List<string> Degradations = new();
        public FrameRecorder Recorder = null!;
    }

    static Recording Record(Action<DrawingContext> draw, int width = 400, int height = 300, double scale = 1, int atlasPage = 1024)
    {
        var dc = new DrawingContext();
        draw(dc);
        var r = new Recording();
        var atlas = new MaskAtlas(null, atlasPage, 4);
        var luts = new GradientLuts(null);
        r.Recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), r.Degradations.Add);
        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        var full = new PixelRect(0, 0, (int)(width * scale), (int)(height * scale));
        r.Recorder.Record(dc.Finish(), r.Graph, full, full, scale, 1, null);
        return r;
    }

    static List<DrawFrameOp> Draws(FrameTarget t) => t.Ops.OfType<DrawFrameOp>().ToList();

    [Fact]
    public void Solid_shapes_merge_into_one_batch_in_order()
    {
        var r = Record(dc =>
        {
            for (int i = 0; i < 100; i++)
            {
                dc.FillRect(new Rect(i * 3, 10, 2, 50), Color.FromRgba((byte)i, 0, 0, 255));
                dc.FillRoundRect(new RoundRect(new Rect(i * 3, 70, 3, 20), 1), Color.FromRgba(0, (byte)i, 0, 255));
            }
            dc.StrokeRect(new Rect(10, 100, 50, 50), Color.Black, new Stroke(2));
            dc.DrawBoxShadow(new RoundRect(new Rect(100, 100, 50, 50), 8), new BoxShadow(0, 2, 8, 0, Color.Black));
        });
        Assert.Equal(202, r.Graph.InstanceCount);
        var op = Assert.IsType<DrawFrameOp>(Assert.Single(r.Graph.Main.Ops));
        Assert.Equal((0, 202), (op.First, op.Count));
        Assert.Equal(GpuBlendState.PremultipliedOver, op.Blend);
        // 顺序不变：矩形与圆角矩形交替
        Assert.Equal(QuadShape.Rect, r.Graph.Instances[0].Kinds.Shape);
        Assert.Equal(QuadShape.RoundRect, r.Graph.Instances[1].Kinds.Shape);
        Assert.Equal(QuadShape.Ring, r.Graph.Instances[200].Kinds.Shape);
        Assert.Equal(QuadShape.OuterShadow, r.Graph.Instances[201].Kinds.Shape);
    }

    [Fact]
    public void Paths_glyphs_and_gradients_share_batches_when_textures_match()
    {
        var r = Record(dc =>
        {
            var g = new LinearGradientBrush(new Point(0, 0), new Point(100, 0), new[] { new GradientStop(0, Color.Black), new GradientStop(1, Color.White) });
            dc.FillCircle(new Point(30, 30), 20, Color.Black);
            dc.FillRect(new Rect(0, 60, 100, 20), g);
            dc.DrawGlyphRun(TextScenes.Run("Batch", 16), new Point(10, 120), Color.Black);
            dc.FillCircle(new Point(80, 30), 20, g);
        });
        // 一页图集 + 一页查找表：全部并为一批（掩码、字形、解析矩形与渐变共用一个管线）
        var op = Assert.IsType<DrawFrameOp>(Assert.Single(r.Graph.Main.Ops));
        Assert.Equal(r.Graph.InstanceCount, op.Count);
        Assert.True(op.Coverage is AtlasPage);
        Assert.True(op.Lut is GradientLuts.LutPage);
    }

    [Fact]
    public void Rect_clips_fold_into_quads_and_rounded_clips_are_analytic()
    {
        var r = Record(dc =>
        {
            dc.Save();
            dc.ClipRect(new Rect(10, 10, 100, 100));                 // 对齐像素：只收缩范围
            dc.FillRect(new Rect(0, 0, 200, 200), Color.Black);
            dc.ClipRoundRect(new RoundRect(new Rect(20, 20, 60, 60), 10)); // 解析裁剪形状
            for (int i = 0; i < 5; i++) dc.FillRect(new Rect(20 + i * 10, 0, 5, 200), Color.White);
            dc.ClipRect(new Rect(30.5f, 30.5f, 40, 40));               // 再嵌套非对齐矩形：外层形状转为蒙版
            dc.FillRect(new Rect(0, 0, 200, 200), Color.Black);
            dc.Restore();
        });
        Assert.Equal(7, r.Graph.InstanceCount);
        var first = r.Graph.Instances[0];
        Assert.Equal(new Vector4(10, 10, 110, 110), first.Bounds);   // 裁剪矩形折进四边形
        Assert.Equal((0f, 0f), (first.Clip.Z, first.Clip.W));
        var shaped = r.Graph.Instances.Slice(1, 5).ToArray();
        Assert.All(shaped, q => Assert.Equal((0f, 1f), (q.Clip.Z, q.Clip.W)));
        var clipShape = Assert.Single(r.Graph.ClipShapes.ToArray());
        Assert.Equal(new Vector4(20, 20, 80, 80), clipShape.Rect);
        Assert.Equal(new Vector4(10), clipShape.RadiiX);
        var nested = r.Graph.Instances[6];
        Assert.Equal((1f, 0f), (nested.Clip.Z, nested.Clip.W));     // 蒙版
        // 不读裁剪槽位的实例与带裁剪的实例同批
        var op = Assert.IsType<DrawFrameOp>(Assert.Single(r.Graph.Main.Ops));
        Assert.IsType<AtlasPage>(op.Clip);
    }

    [Fact]
    public void Blend_modes_that_read_the_target_group_non_overlapping_instances()
    {
        var r = Record(dc =>
        {
            for (int i = 0; i < 4; i++) dc.FillRect(new Rect(i * 30, 0, 20, 20), new Paint(Color.Black, BlendMode.Multiply));   // 不重叠：一组
            for (int i = 0; i < 3; i++) dc.FillRect(new Rect(i * 5, 50, 20, 20), new Paint(Color.Black, BlendMode.Screen));     // 重叠：各自一组
            dc.FillRect(new Rect(0, 100, 10, 10), Color.Black);
        });
        var ops = r.Graph.Main.Ops;
        // 第一组：4 个 Multiply 与第一个 Screen 互不重叠（混合模式按实例记录，可以同组）
        var dst0 = Assert.IsType<DstCopyFrameOp>(ops[0]);
        Assert.Equal(new PixelRect(0, 0, 110, 70), dst0.CopyRect);
        var draw1 = Assert.IsType<DrawFrameOp>(ops[1]);
        Assert.Equal((5, GpuBlendState.Replace), (draw1.Count, draw1.Blend));
        Assert.Same(dst0, draw1.CopyOp);
        // 后两个 Screen 与前一个重叠：各自拷贝一次
        Assert.Equal(2, ops.OfType<DstCopyFrameOp>().Count(o => o.CopyRect.Y == 50));
        Assert.Equal(3, ops.OfType<DstCopyFrameOp>().Count());
        Assert.Equal(GpuBlendState.PremultipliedOver, Assert.IsType<DrawFrameOp>(ops[ops.Count - 1]).Blend);
        Assert.Equal((uint)BlendMode.Multiply + 1, r.Graph.Instances[0].Kinds.Blend);
        Assert.Equal(0u, r.Graph.Instances[r.Graph.InstanceCount - 1].Kinds.Blend);
    }

    [Fact]
    public void Layers_render_before_their_composite_and_trivial_layers_are_skipped()
    {
        var r = Record(dc =>
        {
            dc.PushLayer(new LayerOptions(1f));          // 等价于直接绘制
            dc.FillRect(new Rect(0, 0, 10, 10), Color.Black);
            dc.PopLayer();
            dc.PushLayer(new LayerOptions(0f));          // 不可见
            dc.FillRect(new Rect(0, 0, 10, 10), Color.Black);
            dc.PopLayer();
            dc.PushLayer(new LayerOptions(0.5f, BlendMode.SrcOver, new Rect(20, 20, 50, 40)));
            dc.FillRect(new Rect(0, 0, 100, 100), Color.Black);
            dc.PopLayer();
        });
        var layer = Assert.Single(r.Graph.Layers);
        Assert.Equal(new PixelRect(20, 20, 50, 40), layer.Rect);
        var ops = r.Graph.Main.Ops;
        Assert.Equal(3, ops.Count);
        Assert.IsType<DrawFrameOp>(ops[0]);
        var renderOp = Assert.IsType<RenderLayerFrameOp>(ops[1]);
        Assert.Same(layer, renderOp.Layer);
        var draw2 = Assert.IsType<DrawFrameOp>(ops[2]);
        Assert.True(draw2.Coverage is FrameTarget cov && ReferenceEquals(layer, cov));
        var composite = r.Graph.Instances[draw2.First];
        Assert.Equal(QuadShape.Layer, composite.Kinds.Shape);
        Assert.Equal(0.5f, composite.Color.X);
        // 图层内的矩形被裁到图层范围
        Assert.Equal(new Vector4(20, 20, 70, 60), r.Graph.Instances[Assert.IsType<DrawFrameOp>(layer.Ops[0]).First].Bounds);
    }

    [Theory]
    [InlineData(BlendMode.SrcOver, false)]
    [InlineData(BlendMode.DstOut, true)]
    [InlineData(BlendMode.DstIn, true)]
    [InlineData(BlendMode.Clear, true)]
    [InlineData(BlendMode.Multiply, true)]
    [InlineData(BlendMode.Hue, true)]    // 非可分离模式也读取目标，需要隔离
    public void Opaque_layer_is_isolated_only_when_its_content_reads_the_destination(BlendMode mode, bool isolated)
    {
        // 与软件后端相同（LayerIsolation）：组内读目标的绘制必须作用于组自己的表面
        var r = Record(dc =>
        {
            dc.FillRect(new Rect(0, 0, 40, 40), Color.Parse("#ff0000"));
            dc.PushLayer(new LayerOptions(1f));
            dc.FillRect(new Rect(5, 5, 30, 30), Color.Parse("#0000ff"));
            dc.FillRect(new Rect(15, 15, 10, 10), new Paint(Color.Black, mode));
            dc.PopLayer();
        });
        Assert.Equal(isolated ? 1 : 0, r.Graph.Layers.Count);
    }

    [Fact]
    public void Exponential_display_list_fan_out_is_bounded()
    {
        var leaf = new DrawingContext();
        leaf.FillRect(new Rect(0, 0, 1, 1), Color.Black);
        var list = leaf.Finish();
        for (int i = 0; i < 40; i++)
        {
            var dc = new DrawingContext();
            dc.DrawDisplayList(list);
            dc.DrawDisplayList(list);
            list = dc.Finish();
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = Record(dc => dc.DrawDisplayList(list), 4, 4);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30));
        // 实例数（与实例缓冲）在命令数上限之前就被每帧实例数上限截住
        Assert.Contains(r.Degradations, d => d.Contains("work limit"));
        Assert.Equal(FrameRecorder.MaxInstancesPerFrame, r.Graph.InstanceCount);
        Assert.Single(r.Degradations);
    }

    [Fact]
    public void Fan_out_of_full_screen_fills_is_bounded_by_the_work_limit()
    {
        // 与软件后端相同：几百字节的输入重放出数百万次全屏绘制，GPU 上同样是无界的填充量；按实例覆盖的像素计入工作量
        var leaf = new DrawingContext();
        leaf.FillRect(new Rect(0, 0, 400, 300), Color.Parse("#ff000080"));
        var list = leaf.Finish();
        for (int i = 0; i < 40; i++)
        {
            var dc = new DrawingContext();
            dc.DrawDisplayList(list);
            dc.DrawDisplayList(list);
            list = dc.Finish();
        }
        var r = Record(dc => dc.DrawDisplayList(list));
        Assert.Contains(r.Degradations, d => d.Contains("GPU fill"));
        Assert.InRange(r.Graph.InstanceCount, 1, FrameRecorder.MaxInstancePixelsPerFrame / (400 * 300) + 2);
        Assert.InRange(r.Recorder.InstancePixels, FrameRecorder.MaxInstancePixelsPerFrame, FrameRecorder.MaxInstancePixelsPerFrame + 400 * 300 * 2);
    }

    [Fact]
    public void Fan_out_of_rasterized_paths_is_bounded_by_the_cpu_work_limit()
    {
        // 旋转下的填充走 CPU 掩码；点数超过 PathMaskCache.MaxCachedPoints 的路径不缓存，每次重放都重新光栅化。
        // 工作量上限调低到 2²⁴ 以保持测试快速
        var pb = new PathBuilder().MoveTo(new Point(0, 0));
        for (int i = 0; i < PathMaskCache.MaxCachedPoints + 1000; i++) pb.LineTo(new Point(i % 2 == 0 ? 300 : 0, i * 0.05f));
        var path = pb.Close().ToPath();
        var leaf = new DrawingContext();
        for (int i = 0; i < 8; i++)
        {
            leaf.Save();
            leaf.Transform(Matrix3x2.CreateRotation(0.01f * (i + 1)));
            leaf.FillPath(path, Color.Parse("#0000ff40"));
            leaf.Restore();
        }
        var list = leaf.Finish();
        for (int i = 0; i < 40; i++)
        {
            var dc = new DrawingContext();
            dc.DrawDisplayList(list);
            dc.DrawDisplayList(list);
            list = dc.Finish();
        }
        RasterContext.WorkBudgetOverride = 1 << 24;
        Recording r;
        try
        {
            r = Record(dc => dc.DrawDisplayList(list));
        }
        finally
        {
            RasterContext.WorkBudgetOverride = null;
        }
        Assert.Contains(r.Degradations, d => d.Contains("rasterized"));
        Assert.InRange(r.Recorder.FrameWork, 1 << 24, (1 << 24) + 2_000_000);
    }

    [Fact]
    public void Deep_layer_nesting_degrades_instead_of_allocating_unbounded_targets()
    {
        var r = Record(dc =>
        {
            for (int i = 0; i < 100; i++) dc.PushLayer(new LayerOptions(0.9f));
            dc.FillRect(new Rect(0, 0, 10, 10), Color.Black);
            for (int i = 0; i < 100; i++) dc.PopLayer();
        });
        Assert.Equal(FrameRecorder.MaxLayerDepth, r.Graph.Layers.Count);
        Assert.Contains(r.Degradations, d => d.Contains("nested deeper"));
    }

    [Fact]
    public void Deep_display_list_nesting_is_bounded()
    {
        var inner = new DrawingContext();
        inner.FillRect(new Rect(0, 0, 5, 5), Color.Black);
        var list = inner.Finish();
        for (int i = 0; i < 1000; i++)
        {
            var dc = new DrawingContext();
            dc.Translate(0.01f, 0);
            dc.DrawDisplayList(list);
            list = dc.Finish();
        }
        var r = Record(dc => dc.DrawDisplayList(list));
        Assert.Equal(0, r.Graph.InstanceCount);
        Assert.Contains(r.Degradations, d => d.Contains("nesting"));
    }

    [Fact]
    public void Inline_area_cache_checks_middle_knots_baseline_and_atlas_generation()
    {
        using var atlas = new MaskAtlas(null, 512, 2);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 120, 100);
        Point[] knots = [new(1, 5), new(23, 14), new(45, 46), new(76, 13), new(97, 19)];
        int Record(int frame, float baseline, Color tint)
        {
            using var dc = new DrawingContext();
            dc.FillArea(knots, baseline, tint, smooth: true);
            atlas.BeginFrame(frame);
            luts.BeginFrame(frame);
            recorder.Record(dc.Finish(), graph, full, full, 1, frame, null);
            atlas.EndFrame();
            return recorder.PathMasksRasterized;
        }
        Assert.Equal(1, Record(1, 80, Color.Black));
        Assert.Equal(0, Record(2, 80, Color.White));
        // Bounds and first/last knot are unchanged. A bounds-only key would falsely hit.
        knots[2] = new(45, 42);
        Assert.Equal(1, Record(3, 80, Color.White));
        Assert.Equal(1, Record(4, 80.25f, Color.White));
        Assert.Equal(0, Record(5, 80.25f, Color.Black));
        atlas.Clear();
        Assert.Equal(1, Record(6, 80.25f, Color.Black));
    }

    [Fact]
    public void Repeated_paths_hit_the_mask_cache_across_frames()
    {
        var atlas = new MaskAtlas(null, 512, 2);
        var luts = new GradientLuts(null);
        var cache = new PathMaskCache();
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), cache, null);
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 200, 200);
        for (int frame = 1; frame <= 3; frame++)
        {
            // 每帧新建同形路径对象：缓存按内容命中
            var dc = new DrawingContext();
            // FillCircle now emits a native ellipse and does not participate in the path cache.
            dc.FillPath(new PathBuilder().AddCircle(new Point(50, 50), 30).ToPath(), Color.Black);
            dc.StrokePath(new PathBuilder().MoveTo(10, 10).LineTo(150, 120).ToPath(), Color.Black, new Stroke(3));
            atlas.BeginFrame(frame);
            luts.BeginFrame(frame);
            recorder.Record(dc.Finish(), graph, full, full, 1, frame, null);
            atlas.EndFrame();
            Assert.Equal(frame == 1 ? 2 : 0, recorder.PathMasksRasterized);
        }
        Assert.Equal(4, cache.Hits);
    }

    /// <summary>超过图集页的路径与曲线：内容不变时从第四帧起不再光栅化；每一两帧就变化的（动画）始终用单帧专用页，不占长期缓存。</summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void Oversized_masks_are_retained_only_when_they_repeat(bool curve, int framesPerChange)
    {
        var atlas = new MaskAtlas(null, 64, 2);
        var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 200, 200);
        for (int frame = 1; frame <= 12; frame++)
        {
            float y = framesPerChange > 0 ? 20 + frame / framesPerChange * 1.5f : 20;
            var dc = new DrawingContext();
            Point[] points = [new(10, 100), new(60, y), new(120, 90), new(180, 40)];
            // 一帧里画两次相同的内容：动画路径不能因此被当成重复内容
            for (int k = 0; k < 2; k++)
            {
                if (curve) dc.DrawSmoothCurve(points, Color.Black, new Stroke(2));
                else dc.FillPath(new PathBuilder().MoveTo(points[0]).LineTo(points[1]).LineTo(points[2]).LineTo(points[3]).ToPath(), Color.Black);
            }
            atlas.BeginFrame(frame);
            luts.BeginFrame(frame);
            recorder.Record(dc.Finish(), graph, full, full, 1, frame, null);
            if (framesPerChange > 0)
            {
                Assert.Equal(2, recorder.PathMasksRasterized);
                Assert.Equal(0, atlas.CachedLargePageCount);
            }
            else if (frame >= 4)
            {
                Assert.Equal(0, recorder.PathMasksRasterized);
                Assert.Equal(0, atlas.TransientPageCount);
            }
            atlas.EndFrame();
        }
    }

    [Fact]
    public void Partial_redraw_clears_the_damage_rect_first()
    {
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 100, 100), Color.Black);
        var atlas = new MaskAtlas(null);
        var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        var graph = new FrameGraph();
        recorder.Record(dc.Finish(), graph, new PixelRect(0, 0, 100, 100), new PixelRect(10, 20, 30, 40), 1, 1, Color.White);
        Assert.Equal(GpuBlendState.Replace, Assert.IsType<DrawFrameOp>(graph.Main.Ops[0]).Blend);
        Assert.Equal(new Vector4(10, 20, 40, 60), graph.Instances[0].Bounds);
        Assert.Equal(new Vector4(10, 20, 40, 60), graph.Instances[1].Bounds);   // 绘制也只在受损区域内
    }

    [Fact]
    public void Modal_nested_rect_clips_under_fractional_scale_merge_analytically_without_cpu_mask()
    {
        var dc = new DrawingContext();
        dc.Save();
        // 模拟设置弹窗入场动画：translateY(8px) scale(0.975) + border-radius:8px + 多层 overflow:hidden
        dc.Translate(160f, 70f);
        dc.Transform(Matrix3x2.CreateScale(0.975f, 0.975f));
        dc.ClipRoundRect(new RoundRect(new Rect(0, 0, 1040, 700), 8));
        // titleBar（贴顶边）
        dc.Save();
        dc.ClipRect(new Rect(0, 0, 1040, 36));
        dc.FillRect(new Rect(0, 0, 1040, 36), Color.FromRgba(31, 31, 31, 255));
        dc.Restore();
        // twoColumnBody（贴底边与左右边）-> toc（贴左下）+ scroll（贴右下）
        dc.Save();
        dc.ClipRect(new Rect(0, 36, 1040, 664));
        dc.Save();
        dc.ClipRect(new Rect(0, 36, 220, 664));
        dc.FillRect(new Rect(0, 36, 220, 664), Color.FromRgba(24, 24, 24, 255));
        dc.Restore();
        dc.Save();
        dc.ClipRect(new Rect(220, 36, 820, 664));
        dc.FillRect(new Rect(220, 36, 820, 664), Color.FromRgba(31, 31, 31, 255));
        dc.Restore();
        dc.Restore();
        dc.Restore();

        var atlas = new MaskAtlas(null, 1024, 4);
        var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        recorder.ClearShadowSlots();
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 2720, 1680);
        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        recorder.Record(dc.Finish(), graph, full, full, scale: 2.0, frame: 1, clear: null);

        Assert.Equal(3, graph.InstanceCount);
        for (int i = 0; i < graph.InstanceCount; i++)
        {
            // 全程走解析裁剪形状（Clip.W >= 1 为 ShapeIndex + 1，Clip.Z == 0），零 CPU 蒙版回退
            Assert.Equal(0f, graph.Instances[i].Clip.Z);
            Assert.True(graph.Instances[i].Clip.W >= 1f);
        }
        // 验证合并后的圆角：titleBar 保留顶角、toc 仅保留左下角、scroll 仅保留右下角
        var titleClip = graph.ClipShapes[(int)graph.Instances[0].Clip.W - 1];
        Assert.True(titleClip.RadiiX.X > 0 && titleClip.RadiiX.Y > 0 && titleClip.RadiiX.Z == 0 && titleClip.RadiiX.W == 0);
        var tocClip = graph.ClipShapes[(int)graph.Instances[1].Clip.W - 1];
        Assert.True(tocClip.RadiiX.X == 0 && tocClip.RadiiX.Y == 0 && tocClip.RadiiX.Z == 0 && tocClip.RadiiX.W > 0);
        var scrollClip = graph.ClipShapes[(int)graph.Instances[2].Clip.W - 1];
        Assert.True(scrollClip.RadiiX.X == 0 && scrollClip.RadiiX.Y == 0 && scrollClip.RadiiX.Z > 0 && scrollClip.RadiiX.W == 0);
        var op = Assert.IsType<DrawFrameOp>(Assert.Single(graph.Main.Ops));
        Assert.Null(op.Clip);
        Assert.Equal(0, atlas.TransientPageCount);
        Assert.Equal(0, atlas.CachedLargePageCount);
        // 池是进程级静态的，并行运行的其他测试会往里放缓冲；只看本录制器有没有租用
        Assert.False(recorder.RentedClipMaskThisFrame);
        Assert.Equal(0, recorder.FrameWork);
    }

    [Fact]
    public void Backdrop_clip_promotes_only_after_repetition_and_expires_with_its_atlas_page()
    {
        using var atlas = new MaskAtlas(null, pageSize: 64);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 220, 180);
        var filter = new Filter(FilterOperation.Refract(14, 8, 0.3f));

        var first = Record(1, 0.05f);
        Assert.True(first.IsTransient);
        var changed = Record(2, 0.06f);
        Assert.True(changed.IsTransient);
        Assert.Equal(0, atlas.CachedLargePageCount);
        var promoted = Record(3, 0.06f);
        Assert.False(promoted.IsTransient);
        Assert.Same(promoted, Record(4, 0.06f));
        Assert.Equal(0, recorder.FrameWork);
        Assert.True(Record(13, 0.06f).IsTransient);
        Assert.Equal(0, atlas.CachedLargePageCount);

        AtlasPage Record(long frame, float angle)
        {
            var dc = new DrawingContext();
            dc.Transform(Matrix3x2.CreateRotation(angle));
            dc.DrawBackdrop(new RoundRect(new Rect(30, 30, 140, 90), 16), filter);
            atlas.BeginFrame(frame);
            luts.BeginFrame(frame);
            recorder.Record(dc.Finish(), graph, full, full, 1, frame, null);
            var page = Assert.IsType<DrawFrameOp>(graph.Main.Ops[^1]).Clip;
            atlas.EndFrame();
            return Assert.IsType<AtlasPage>(page);
        }
    }

    [Fact]
    public void Large_blur_nine_slice_shadow_exceeding_atlas_budget_skips_cpu_rasterization()
    {
        var rasterizer = new Rasterizer();
        var shadows = new ShadowRasterizer(rasterizer, new ShadowRasterizer.MaskCache(1 << 20));
        var cmd = new BoxShadowCmd
        {
            Shape = new RoundRect(new Rect(160, 70, 1040, 700), 8),
            OffsetX = 0,
            OffsetY = 18,
            Blur = 50,
            Spread = 0,
            Color = Color.FromRgba(0, 0, 0, 173),
            Inset = 0,
        };
        var window = new PixelRect(0, 0, 2720, 1680);
        bool ok = shadows.TryComputeAtlasPatch(cmd, Matrix3x2.CreateScale(2f), window, window, maxMaskDim: 960, maxMaskPixels: 360_000, out _, out bool invisible);
        Assert.False(ok);
        Assert.False(invisible);
        // 超出图集预算时在 CPU 光栅化之前直接早退，零浮点缓存分配、零光栅化工作量
        Assert.Equal(0, shadows.CachedFloats);
        Assert.Equal(0, rasterizer.Work);
    }

    [Fact]
    public void Bounded_buffer_pool_enforces_total_cap_and_releases_on_clear()
    {
        var pool = new BoundedBufferPool<float>(maxArrayLength: 1 << 16, maxTotalBytes: 256 << 10, maxArraysPerBucket: 4);
        var a = pool.Rent(1 << 15); // 128 KiB
        var b = pool.Rent(1 << 15); // 128 KiB
        var c = pool.Rent(1 << 15); // 128 KiB (exceeds 256 KiB total cap on return)
        var huge = pool.Rent(1 << 18); // unpooled (> maxArrayLength)

        Assert.Equal(1 << 18, huge.Length);
        pool.Return(a);
        pool.Return(b);
        pool.Return(c);
        pool.Return(huge);

        Assert.Equal(256 << 10, pool.PooledBytes);
        pool.Clear();
        Assert.Equal(0, pool.PooledBytes);
    }
}
