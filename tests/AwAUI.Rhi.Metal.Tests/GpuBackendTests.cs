using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.RenderTests;
using AwAUI.Scene;
using Xunit.Abstractions;
using AwAUI.Rhi.Metal.Interop;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>GPU 后端在 Metal 上的行为：跨帧缓存、图集淘汰、局部重画、交换链、设备资源重建、回读格式。</summary>
public class GpuBackendTests
{
    readonly ITestOutputHelper _output;

    public GpuBackendTests(ITestOutputHelper output) => _output = output;

    [MetalFact]
    public void Smooth_area_preserves_open_stroke_and_saved_frame_across_deferred_masks()
    {
        lock (MetalTestSupport.Lock)
        {
            using var target = (GpuRenderTarget)MetalTestSupport.Backend.CreateOffscreenTarget(new PixelSize(64, 64), 1);
            byte[] Render(DisplayList list)
            {
                target.Render(list, new RenderOptions(Color.White));
                target.WaitForGpu();
                using var image = Read(target);
                return image.ToRgbaUnpremultiplied();
            }
            DisplayList Record(bool inline, int offset) => Scene(dc =>
            {
                Scenes.DrawSplineArea(dc, inline, offset);
                dc.Translate(1, 3);
                Scenes.DrawSplineArea(dc, inline, -offset - 5, dashed: true);
            });
            var saved = Record(true, 0);
            var first = Render(saved);
            var changed = Render(Record(true, 7));
            Assert.False(first.AsSpan().SequenceEqual(changed));
            Assert.True(first.AsSpan().SequenceEqual(Render(Record(false, 0))));
            Assert.True(changed.AsSpan().SequenceEqual(Render(Record(false, 7))));
            Assert.True(first.AsSpan().SequenceEqual(Render(saved)));
        }
    }

    [MetalFact]
    public void Deferred_masks_keep_separate_dashes_and_unions_across_frames()
    {
        lock (MetalTestSupport.Lock)
        {
            using var target = (GpuRenderTarget)MetalTestSupport.Backend.CreateOffscreenTarget(new PixelSize(64, 64), 1);
            byte[] Render(DisplayList list)
            {
                target.Render(list, new RenderOptions(Color.White));
                target.WaitForGpu();
                using var image = Read(target);
                return image.ToRgbaUnpremultiplied();
            }
            var saved = Scene(dc => Scenes.DrawMixedPrimitives(dc, true, 0));
            var original = Render(saved);
            var changed = Render(Scene(dc => Scenes.DrawMixedPrimitives(dc, true, 9)));
            Assert.False(original.AsSpan().SequenceEqual(changed));
            Assert.True(original.AsSpan().SequenceEqual(Render(Scene(dc => Scenes.DrawMixedPrimitives(dc, false, 0)))));
            Assert.True(changed.AsSpan().SequenceEqual(Render(Scene(dc => Scenes.DrawMixedPrimitives(dc, false, 9)))));
            Assert.True(original.AsSpan().SequenceEqual(Render(saved)));
        }
    }

    [MetalFact]
    public void Solid_circle_run_matches_individual_instances_with_overlap_and_clip()
    {
        lock (MetalTestSupport.Lock)
        {
            var points = Enumerable.Range(0, 1100).Select(i => new Point(i % 77 * 1.25f - 8, i / 77 * 5.5f)).ToArray();
            var paint = new Paint(Color.Parse("#0e6fd342"));
            using var target = (GpuRenderTarget)MetalTestSupport.Backend.CreateOffscreenTarget(new PixelSize(96, 80), 1);
            byte[] Render(bool batch)
            {
                var list = Scene(dc =>
                {
                    dc.ClipRect(new Rect(4, 4, 80, 60), false);
                    dc.FillRect(new Rect(0, 0, 48, 48), Color.Black);
                    if (batch) dc.FillCircles(points, 2.75f, paint);
                    else foreach (var p in points) dc.FillCircle(p, 2.75f, paint);
                    dc.FillRect(new Rect(6, 5, 10, 12), Color.White);
                    // 不同的批头、非零 baseInstance，以及从常规四边形切回紧凑圆的绑定。
                    dc.Translate(3.5f, 1);
                    if (batch) dc.FillCircles(points.AsSpan(0, 96), 1.5f, Color.Black);
                    else foreach (var p in points.AsSpan(0, 96)) dc.FillCircle(p, 1.5f, Color.Black);
                });
                target.Render(list, new RenderOptions(Color.White));
                target.WaitForGpu();
                using var image = Read(target);
                return image.ToRgbaUnpremultiplied();
            }
            Assert.True(Render(false).AsSpan().SequenceEqual(Render(true)));
        }
    }

    static DisplayList Scene(Action<DrawingContext> draw)
    {
        var dc = new DrawingContext();
        draw(dc);
        return dc.Finish();
    }

    static void AssertClose(Bitmap expected, Bitmap actual, string name, double maxOver8Percent = 0.3)
    {
        var diff = ImageDiff.Compare(expected, actual);
        if (diff.Over8Percent > maxOver8Percent || diff.MaxDiff > 64)
        {
            MetalTestSupport.Save(actual, name + ".gpu");
            MetalTestSupport.Save(expected, name + ".software");
            diff.SaveDiff(name);
            Assert.Fail($"{name}: {diff}");
        }
    }

    static unsafe Bitmap Read(RenderTarget target)
    {
        var size = target.PixelSize;
        var bmp = new Bitmap(size);
        target.ReadPixels(new PixelRect(0, 0, size.Width, size.Height), new Span<byte>((void*)bmp.Address, bmp.RowBytes * size.Height), PixelFormat.Rgba8888);
        return bmp;
    }

    [MetalFact]
    public void Static_scene_reuses_glyph_and_path_caches_on_later_frames()
    {
        var dc = new DrawingContext();
        TextScenes.PaintScene(dc);
        Scenes.Strokes(dc);
        var list = dc.Finish();
        lock (MetalTestSupport.Lock)
        {
            // 图集跨用例复用时，字形和路径所在的页取决于用例顺序，同一场景的批次数会变。
            using var backend = new GpuRenderBackend(MetalTestSupport.Backend.Device, ownsDevice: false);
            using var target = (GpuRenderTarget)backend.CreateOffscreenTarget(new PixelSize(360, 220), 1);
            target.Render(list, new RenderOptions(Color.White));
            target.Render(list, new RenderOptions(Color.White));
            target.WaitForGpu();
            var stats = target.LastFrameStats!;
            _output.WriteLine(stats.ToString());
            Assert.Equal(0, stats.GlyphsRasterized);
            Assert.Equal(0, stats.PathMasksRasterized);
            Assert.True(stats.DrawCalls <= 12, $"{stats.DrawCalls} draw calls");
            // GpuTime 来自命令缓冲的时间戳，GitHub macOS 虚拟机的半虚拟化 GPU 上有时拿不到；与缓存复用无关，不在这里断言
        }
    }

    [MetalFact]
    public void Retained_oversized_masks_draw_the_same_pixels_and_upload_once()
    {
        static DisplayList Chart(float peak) => Scene(dc =>
        {
            Point[] knots = [new(0, 300), new(400, peak), new(800, 260), new(1290, 40)];
            dc.DrawSmoothCurve(knots, Color.Black, new Stroke(3), 380, new Color(0.2f, 0.4f, 0.9f, 0.4f));
            dc.FillPath(new PathBuilder().MoveTo(5, 390).LineTo(700, peak + 90).LineTo(1295, 390).Close().ToPath(), new Color(0.9f, 0.3f, 0.1f, 0.5f));
        });
        lock (MetalTestSupport.Lock)
        {
            using var backend = new GpuRenderBackend(MetalTestSupport.Backend.Device, ownsDevice: false);
            using var target = (GpuRenderTarget)backend.CreateOffscreenTarget(new PixelSize(1300, 400), 1);
            byte[] Frame(float peak)
            {
                target.Render(Chart(peak), new RenderOptions(Color.White));
                target.WaitForGpu();
                using var image = Read(target);
                return image.ToRgbaUnpremultiplied();
            }
            var first = Frame(50);
            for (int i = 0; i < 4; i++) Assert.True(first.AsSpan().SequenceEqual(Frame(50)));
            Assert.Equal(0, target.LastFrameStats!.PathMasksRasterized);
            Assert.True(target.LastFrameStats.UploadBytes < 64 << 10, $"{target.LastFrameStats.UploadBytes} bytes uploaded");
            // 内容变化后不能再用旧掩码；变回来后结果与第一帧相同
            Assert.False(first.AsSpan().SequenceEqual(Frame(120)));
            Assert.True(first.AsSpan().SequenceEqual(Frame(50)));
        }
    }

    [MetalFact]
    public void Tiny_atlas_evicts_pages_between_frames_without_corrupting_output()
    {
        var a = Scene(TextScenes.Sizes);
        var b = Scene(GpuScenes.ManyPaths);
        using var expectedA = MetalTestSupport.RenderSoftware(a, 560, 400);
        using var expectedB = MetalTestSupport.RenderSoftware(b, 560, 400);
        lock (MetalTestSupport.Lock)
        {
            // 256×256 的页、最多 2 页：每帧都要淘汰，单帧内还会临时超出上限
            using var backend = new GpuRenderBackend(MetalTestSupport.Backend.Device, ownsDevice: false, atlasPageSize: 256, atlasMaxPages: 2);
            using var target = backend.CreateOffscreenTarget(new PixelSize(560, 400), 1);
            for (int i = 0; i < 4; i++)
            {
                var (list, expected) = i % 2 == 0 ? (a, expectedA) : (b, expectedB);
                target.Render(list, new RenderOptions(Color.White));
                using var actual = Read(target);
                AssertClose(expected, actual, $"tiny-atlas-{i}");
            }
            Assert.True(backend.Statistics.AtlasEvictions > 0);
        }
    }

    [MetalFact]
    public void Damage_rect_only_redraws_that_area()
    {
        var a = Scene(Scenes.Shapes);
        var b = Scene(Scenes.Gradients);
        var damage = new PixelRect(30, 20, 120, 80);
        lock (MetalTestSupport.Lock)
        {
            using var software = new AwAUI.Render.SoftwareRenderBackend();
            using var swTarget = (AwAUI.Render.BitmapRenderTarget)software.CreateOffscreenTarget(new PixelSize(300, 160), 1);
            swTarget.Render(a, new RenderOptions(Color.White));
            swTarget.Render(b, new RenderOptions(new Color(0.9f, 0.9f, 1f), damage));

            using var target = MetalTestSupport.Backend.CreateOffscreenTarget(new PixelSize(300, 160), 1);
            target.Render(a, new RenderOptions(Color.White));
            target.Render(b, new RenderOptions(new Color(0.9f, 0.9f, 1f), damage));
            using var actual = Read(target);
            AssertClose(swTarget.Bitmap, actual, "damage");
        }
    }

    [MetalFact]
    public void Readback_converts_to_bgra()
    {
        var list = Scene(dc => dc.FillRect(new Rect(0, 0, 4, 4), new Color(1, 0, 0, 1)));
        lock (MetalTestSupport.Lock)
        {
            using var target = MetalTestSupport.Backend.CreateOffscreenTarget(new PixelSize(4, 4), 1);
            target.Render(list, new RenderOptions(Color.White));
            var px = new byte[2 * 1 * 4];
            target.ReadPixels(new PixelRect(1, 1, 2, 1), px, PixelFormat.Bgra8888);
            Assert.Equal(new byte[] { 0, 0, 255, 255, 0, 0, 255, 255 }, px);
        }
    }

    [MetalFact]
    public void Invalidated_device_resources_are_rebuilt()
    {
        var dc = new DrawingContext();
        TextScenes.ClipAndLayers(dc);
        var list = dc.Finish();
        using var expected = MetalTestSupport.RenderSoftware(list, 360, 200);
        lock (MetalTestSupport.Lock)
        {
            using var backend = new GpuRenderBackend(MetalTestSupport.Backend.Device, ownsDevice: false);
            using var target = backend.CreateOffscreenTarget(new PixelSize(360, 200), 1);
            target.Render(list, new RenderOptions(Color.White));
            backend.InvalidateDeviceResources();
            target.Render(list, new RenderOptions(Color.White));
            using var actual = Read(target);
            AssertClose(expected, actual, "invalidate");
        }
    }

    [MetalFact]
    public void Masks_larger_than_an_atlas_page_use_transient_pages()
    {
        var list = Scene(dc =>
        {
            dc.FillCircle(new Point(1100, 300), 1000, Color.Parse("#3949ab"));
            dc.Save();
            dc.ClipPath(VectorPath.FromEllipse(new Rect(10, 10, 2380, 580)));
            dc.FillRect(new Rect(0, 0, 2400, 600), Color.Parse("#ff704380"));
            dc.Restore();
        });
        using var expected = MetalTestSupport.RenderSoftware(list, 2400, 600);
        using var actual = MetalTestSupport.RenderGpu(list, 2400, 600);
        AssertClose(expected, actual, "large-masks");
    }

    sealed class LayerSurface : NativeSurface, IMetalLayerSurface
    {
        public LayerSurface(IntPtr layer, PixelSize size) { MetalLayer = layer; Size = size; }
        public IntPtr MetalLayer { get; }
        public override PixelSize Size { get; }
        public override double Scale => 2;
    }

    public static IEnumerable<object[]> SwapchainScenes => new[] { new object[] { "demo" }, new object[] { "blend" } };

    /// <summary>交换链（BGRA8 可绘制纹理）：演示场景，以及读目标的混合模式（BGRA 的目标拷贝）。</summary>
    [MetalTheory]
    [MemberData(nameof(SwapchainScenes))]
    public void Renders_into_a_CAMetalLayer_swapchain(string sceneName)
    {
        DisplayList list;
        if (sceneName == "demo")
        {
            list = new RenderDemo.DemoScene { Time = 0.3 }.Build(new Size(320, 220));
        }
        else
        {
            var dc = new DrawingContext();
            TextScenes.PaintScene(dc);
            Scenes.BlendModes(dc);
            list = dc.Finish();
        }
        using var expected = MetalTestSupport.RenderSoftware(list, 320, 220, 2);
        lock (MetalTestSupport.Lock)
        {
            var backend = MetalTestSupport.Backend;
            var device = (MetalDevice)backend.Device;
            IntPtr layer;
            using (AutoreleasePool.Push())
                layer = ObjC.Retain(ObjC.Send(ObjC.Class("CAMetalLayer"), ObjC.Sel("layer")));
            try
            {
                // 1. 直接检查可绘制纹理（BGRA8）的内容：呈现前在同一个命令缓冲里回读
                using (var swapchain = device.CreateSwapchain(layer, new PixelSize(640, 440)))
                {
                    var texture = swapchain.AcquireNextTexture();
                    Assert.NotNull(texture);
                    Assert.Equal(GpuTextureFormat.Bgra8Unorm, texture!.Format);
                    GpuReadback readback;
                    using (var commands = device.BeginCommands())
                    {
                        backend.RenderFrame(commands, list, texture, 2, new PixelRect(0, 0, 640, 440), Color.White);
                        readback = commands.ReadTexture(texture, new PixelRect(0, 0, 640, 440));
                        commands.Present(swapchain);
                        commands.Submit();
                    }
                    using var actual = new Bitmap(new PixelSize(640, 440), PixelFormat.Bgra8888);
                    using (readback)
                        unsafe { readback.CopyTo(new Span<byte>((void*)actual.Address, actual.RowBytes * 440), actual.RowBytes); }
                    using var rgba = new Bitmap(actual.Size);
                    actual.CopyTo(rgba);
                    AssertClose(expected, rgba, "swapchain-drawable-" + sceneName);
                }

                // 2. 公开路径：NativeSurface 提供 IMetalLayerSurface → RenderTarget
                using var target = backend.CreateRenderTarget(new LayerSurface(layer, new PixelSize(640, 440)));
                Assert.Equal(new PixelSize(640, 440), target.PixelSize);
                for (int i = 0; i < 5; i++) target.Render(list, new RenderOptions(Color.White));
                ((GpuRenderTarget)target).WaitForGpu();
                using var shot = Read(target);
                AssertClose(expected, shot, "swapchain-target-" + sceneName);
            }
            finally
            {
                ObjC.Release(layer);
            }
        }
    }

    /// <summary>委托给真实设备，按需让图层纹理的创建失败（模拟显存不足）。</summary>
    sealed class FlakyDevice : GpuDevice
    {
        readonly GpuDevice _inner;
        public FlakyDevice(GpuDevice inner) => _inner = inner;
        public bool FailLayerTextures;
        public override string Name => _inner.Name;
        public override string Api => _inner.Api;
        public override GpuCapabilities Capabilities => _inner.Capabilities;
        public override GpuTexture CreateTexture(in GpuTextureDesc desc) =>
            FailLayerTextures && desc.Label == "AwAUI offscreen" ? throw new GpuException("Simulated out of GPU memory.") : _inner.CreateTexture(desc);
        public override GpuSwapchain CreateSwapchain(NativeSurface surface) => _inner.CreateSwapchain(surface);
        public override GpuCommandList BeginCommands() => _inner.BeginCommands();
        public override void WaitIdle() => _inner.WaitIdle();
        public override void Dispose() { }
    }

    /// <summary>
    /// 回归：编码到一半失败时（图层纹理创建失败），图集与查找表的上传已录进被丢弃的命令列表，但缓存认为内容已在 GPU 上：
    /// 之后的帧命中路径掩码缓存与查找表，画出的是从未上传的内容（圆与渐变消失）。
    /// </summary>
    [MetalFact]
    public void Failed_frame_does_not_leave_caches_pointing_at_unuploaded_content()
    {
        var list = Scene(dc =>
        {
            dc.FillCircle(new Point(60, 50), 40, Color.Parse("#3949ab"));
            dc.FillRect(new Rect(110, 10, 100, 80), new LinearGradientBrush(new Point(110, 0), new Point(210, 0),
                new[] { new GradientStop(0, Color.Parse("#ff5252")), new GradientStop(1, Color.Parse("#448aff")) }));
            dc.PushLayer(new LayerOptions(0.5f));
            dc.FillRect(new Rect(20, 60, 180, 30), Color.Parse("#2e7d32"));
            dc.PopLayer();
        });
        using var expected = MetalTestSupport.RenderSoftware(list, 220, 100);
        lock (MetalTestSupport.Lock)
        {
            var device = new FlakyDevice(MetalTestSupport.Backend.Device) { FailLayerTextures = true };
            using var backend = new GpuRenderBackend(device, ownsDevice: false);
            using var target = backend.CreateOffscreenTarget(new PixelSize(220, 100), 1);
            Assert.Throws<GpuException>(() => target.Render(list, new RenderOptions(Color.White)));
            device.FailLayerTextures = false;
            target.Render(list, new RenderOptions(Color.White));
            using var actual = Read(target);
            AssertClose(expected, actual, "failed-frame-recovery");
        }
    }

    [MetalFact]
    public void Retained_layers_cache_and_composite_with_software_parity()
    {
        var bg = Scene(dc => dc.FillRect(new Rect(0, 0, 120, 100), Color.White));
        var box = Scene(dc => dc.FillRect(new Rect(0, 0, 30, 30), Color.Parse("#e53935")));
        var frame1 = new SceneFrame(1, new PixelSize(120, 100), 1.0,
            new ContentLayer(new LayerId(1), new Rect(0, 0, 120, 100), bg,
                children: new[]
                {
                    new ContentLayer(new LayerId(2), new Rect(0, 0, 30, 30), box,
                        CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(20, 15))),
                }));
        var frame2 = new SceneFrame(2, new PixelSize(120, 100), 1.0,
            new ContentLayer(new LayerId(1), new Rect(0, 0, 120, 100), bg,
                children: new[]
                {
                    new ContentLayer(new LayerId(2), new Rect(0, 0, 30, 30), box,
                        CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(50, 30)).WithOpacity(0.5f)),
                }));

        using var expected = MetalTestSupport.RenderSoftware(frame2.Flatten(), 120, 100);
        lock (MetalTestSupport.Lock)
        {
            using var backend = new GpuRenderBackend(MetalTestSupport.Backend.Device, ownsDevice: false);
            Assert.True(backend.Capabilities.HasFlag(BackendCapabilities.RetainedLayers));
            using var target = (GpuRenderTarget)backend.CreateOffscreenTarget(new PixelSize(120, 100), 1);
            var sceneTarget = target.GetFeature<SceneRenderTarget>();
            Assert.NotNull(sceneTarget);

            sceneTarget!.RenderScene(frame1, new RenderOptions(Color.White));
            Assert.Equal(2, backend.Statistics.RetainedLayerMisses);
            Assert.Equal(0, backend.Statistics.RetainedLayerHits);

            sceneTarget.RenderScene(frame2, new RenderOptions(Color.White));
            Assert.Equal(2, backend.Statistics.RetainedLayerMisses);
            Assert.Equal(2, backend.Statistics.RetainedLayerHits);

            using var actual = Read(target);
            AssertClose(expected, actual, "metal-retained-layers");
        }
    }

    sealed class TrackingSwapchain : GpuSwapchain
    {
        readonly GpuSwapchain _inner;
        readonly Action _onAcquire;
        public bool ReturnNull;
        public PixelSize? OverrideSize;
        public int AcquireCount;

        public TrackingSwapchain(GpuSwapchain inner, Action onAcquire)
        {
            _inner = inner;
            _onAcquire = onAcquire;
        }

        public override PixelSize Size => OverrideSize ?? _inner.Size;
        public override GpuTextureFormat Format => _inner.Format;
        public override void Resize(PixelSize size) => _inner.Resize(size);

        public override GpuTexture? AcquireNextTexture()
        {
            AcquireCount++;
            _onAcquire();
            return ReturnNull ? null : _inner.AcquireNextTexture();
        }

        internal GpuSwapchain Inner => _inner;
        protected override void Release() => _inner.Dispose();
    }

    sealed class TrackingCommandList : GpuCommandList
    {
        readonly GpuCommandList _inner;
        public TrackingCommandList(GpuCommandList inner) => _inner = inner;
        public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256) => _inner.Upload(data, alignment);
        public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes) => _inner.UploadTexture(texture, region, data, rowBytes);
        public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY) => _inner.CopyTexture(source, sourceRect, destination, destinationX, destinationY);
        public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc) => _inner.BeginRenderPass(in desc);
        public override void Present(GpuSwapchain swapchain) => _inner.Present(swapchain is TrackingSwapchain t ? t.Inner : swapchain);
        public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect) => _inner.ReadTexture(texture, rect);
        public override GpuSubmission Submit() => _inner.Submit();
        public override void Dispose() => _inner.Dispose();
    }

    sealed class OrderCheckingDevice : GpuDevice
    {
        readonly GpuDevice _inner;
        public readonly List<string> Events = new();
        public OrderCheckingDevice(GpuDevice inner) => _inner = inner;
        public override string Name => _inner.Name;
        public override string Api => _inner.Api;
        public override GpuCapabilities Capabilities => _inner.Capabilities;
        public override GpuTexture CreateTexture(in GpuTextureDesc desc) => _inner.CreateTexture(in desc);
        public override GpuSwapchain CreateSwapchain(NativeSurface surface) => _inner.CreateSwapchain(surface);
        public override GpuCommandList BeginCommands()
        {
            Events.Add("BeginCommands");
            return new TrackingCommandList(_inner.BeginCommands());
        }
        public override void WaitIdle() => _inner.WaitIdle();
        public override void Dispose() { }
    }

    /// <summary>
    /// 延迟获取交换链纹理：先在 CPU 完成录制再调用 AcquireNextTexture；丢帧后下一帧不丢图集脏区；
    /// 交换链返回与预录尺寸不同的纹理时自动按真实尺寸重录。
    /// </summary>
    [MetalFact]
    public void Surface_render_defers_acquire_preserves_dirty_uploads_on_drop_and_handles_size_mismatch()
    {
        var list = Scene(dc =>
        {
            dc.FillRect(new Rect(0, 0, 160, 100), Color.Parse("#1e1e1e"));
            dc.DrawGlyphRun(TextScenes.Run("Deferred Acquire", 16), new Point(12, 42), Color.Parse("#d4d4d4"));
            dc.FillCircle(new Point(130, 68), 18, Color.Parse("#4fc1ff"));
        });
        using var expected = MetalTestSupport.RenderSoftware(list, 160, 100, 1);

        lock (MetalTestSupport.Lock)
        {
            var rawDevice = (MetalDevice)MetalTestSupport.Backend.Device;
            var device = new OrderCheckingDevice(rawDevice);
            using var backend = new GpuRenderBackend(device, ownsDevice: false);
            IntPtr layer;
            using (AutoreleasePool.Push())
                layer = ObjC.Retain(ObjC.Send(ObjC.Class("CAMetalLayer"), ObjC.Sel("layer")));
            try
            {
                var innerSwapchain = rawDevice.CreateSwapchain(layer, new PixelSize(160, 100));
                int glyphsAtAcquire = -1;
                var tracking = new TrackingSwapchain(innerSwapchain, () =>
                {
                    device.Events.Add("AcquireNextTexture");
                    glyphsAtAcquire = backend.Statistics.CachedGlyphs;
                });
                using var target = backend.CreateRenderTarget(tracking, scale: 1);

                // 1. 首帧模拟丢帧（nextDrawable 返回 null）：录制已在 Acquire 之前完成，且不调用 BeginCommands
                tracking.ReturnNull = true;
                target.Render(list, new RenderOptions(Color.White));
                Assert.False(target.LastFramePresented);
                Assert.True(glyphsAtAcquire > 0);
                Assert.Equal(new[] { "AcquireNextTexture" }, device.Events);

                // 2. 下一帧恢复正常呈现：上一帧写入图集但未上传的字形必须正确上传并像素一致
                device.Events.Clear();
                tracking.ReturnNull = false;
                target.Render(list, new RenderOptions(Color.White));
                Assert.True(target.LastFramePresented);
                Assert.Equal(new[] { "AcquireNextTexture", "BeginCommands" }, device.Events);
                target.WaitForGpu();
                using var recovered = Read(target);
                AssertClose(expected, recovered, "deferred-acquire-after-drop");

                // 3. 模拟预录尺寸与交换链实际返回纹理尺寸不一致：自动重录后正常呈现
                tracking.OverrideSize = new PixelSize(120, 80);
                target.Render(list, new RenderOptions(Color.White));
                Assert.True(target.LastFramePresented);
                target.WaitForGpu();
                tracking.OverrideSize = null;
                using var resized = Read(target);
                AssertClose(expected, resized, "deferred-acquire-size-mismatch");
            }
            finally
            {
                ObjC.Release(layer);
            }
        }
    }

    /// <summary>
    /// 回归 #257：不透明纯色圆头圆角折线在插入共线点或密集弯曲采样点时，相邻胶囊的抗锯齿边缘不得发生双重混合加粗。
    /// </summary>
    [MetalFact]
    public void DrawPolyline_round_cap_and_join_has_no_aa_seam_thickening()
    {
        var pen = new Stroke(3, StrokeCap.Round, StrokeJoin.Round);
        var dc = new DrawingContext();
        // 第一条：仅首尾两点
        dc.DrawPolyline([new Point(16, 16), new Point(112, 16)], Color.Black, pen);
        // 第二条：每 4 DIP 插入共线点（25 点）
        var collinear = Enumerable.Range(0, 25).Select(i => new Point(16 + 4 * i, 32)).ToArray();
        dc.DrawPolyline(collinear, Color.Black, pen);
        // 第三条：10 点微曲折线（< 16 段，走 R8Unorm QuadFast Max 路径）
        var shortCurved = Enumerable.Range(0, 10).Select(i => new Point(16 + 10 * i, 48 + MathF.Sin(i * 0.6f) * 2.5f)).ToArray();
        dc.DrawPolyline(shortCurved, Color.Black, pen);
        // 第四条：25 点密集微曲折线（>= 16 段，走 R8Unorm CapsuleRun Max 紧凑流路径）
        var longCurved = Enumerable.Range(0, 25).Select(i => new Point(16 + 4 * i, 64 + MathF.Sin(i * 0.25f) * 3f)).ToArray();
        dc.DrawPolyline(longCurved, Color.Black, pen);
        var list = dc.Finish();

        using var expected = MetalTestSupport.RenderSoftware(list, 160, 80, 1, Color.Transparent);
        using var actual = MetalTestSupport.RenderGpu(list, 160, 80, 1, Color.Transparent);

        // 1. 两条水平折线（2 点 vs 25 共线点）在内部边缘像素（x = 24..39, y = 中心线 - 2）的 Alpha 必须完全一致
        for (int x = 24; x < 40; x++)
        {
            float a1 = actual.GetPixel(x, 14).A;
            float a2 = actual.GetPixel(x, 30).A;
            Assert.Equal(a1, a2);
        }

        // 2. 包含短/长密集弯曲折线的整张图与软件渲染器高度一致（绝不出现 +54/255 级周期性抗锯齿接缝加粗）
        var diff = ImageDiff.Compare(expected, actual);
        Assert.True(diff.MaxDiff <= 24 && diff.Over24Percent == 0, $"DrawPolyline GPU vs Software diff too large: {diff}");
    }
}
