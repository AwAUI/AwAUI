using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;

namespace AwAUI.RenderTests;

/// <summary>
/// 3D 透视图层（<see cref="DrawOp.PushPerspectiveLayer"/>）与零拷贝外部 GPU 表面互操作（<see cref="DrawOp.DrawGpuSurface"/> /
/// <see cref="GpuInteropFeature"/>）的软件光栅与 GPU 后端综合测试。
/// </summary>
public class PerspectiveAndGpuInteropTests
{
    // ---------------------------------------------------------------- 工具方法

    static Bitmap MakeSolidBitmap(int w, int h, Color color)
    {
        var rgba = new byte[w * h * 4];
        byte r = (byte)(color.R * 255f + 0.5f);
        byte g = (byte)(color.G * 255f + 0.5f);
        byte b = (byte)(color.B * 255f + 0.5f);
        byte a = (byte)(color.A * 255f + 0.5f);
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = r;
            rgba[i + 1] = g;
            rgba[i + 2] = b;
            rgba[i + 3] = a;
        }
        return Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(w, h));
    }

    static Color ReadPixel(Bitmap bmp, int x, int y)
    {
        var row = bmp.GetRow(y);
        int o = x * 4;
        if (bmp.Format == PixelFormat.Bgra8888)
            return new Color(row[o + 2] / 255f, row[o + 1] / 255f, row[o] / 255f, row[o + 3] / 255f);
        return new Color(row[o] / 255f, row[o + 1] / 255f, row[o + 2] / 255f, row[o + 3] / 255f);
    }

    static Matrix4x4 CreatePerspectiveRotateY(float cx, float cy, float angleRad, float perspectiveDistance)
    {
        // CSS perspective(d) + rotateY(angle) 绕中心 (cx, cy)：
        // 行向量约定 [x, y, z, 1] * M，P.M34 = -1/d 使 +z 靠近观察者（w < 1，放大），-z 远离观察者（w > 1，缩小）
        var p = Matrix4x4.Identity;
        p.M34 = -1f / perspectiveDistance;
        return Matrix4x4.CreateTranslation(-cx, -cy, 0f)
            * Matrix4x4.CreateRotationY(angleRad)
            * p
            * Matrix4x4.CreateTranslation(cx, cy, 0f);
    }

    // ---------------------------------------------------------------- 软件后端：PushPerspectiveLayer

    [Fact]
    public void Software_PerspectiveLayer_IdentityTransform_MatchesOrthographicFill()
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var expectedTarget = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(120, 100), 1.0);
        using var actualTarget = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(120, 100), 1.0);

        var rect = new Rect(20, 15, 60, 50);
        var fill = Color.Parse("#e11d48");

        var dcExpected = new DrawingContext();
        dcExpected.FillRect(rect, fill);
        expectedTarget.Render(dcExpected.Finish(), new RenderOptions(Color.White));

        var dcActual = new DrawingContext();
        dcActual.PushPerspectiveLayer(Matrix4x4.Identity, new LayerOptions(1f, BlendMode.SrcOver, rect));
        dcActual.FillRect(rect, fill);
        dcActual.PopLayer();
        actualTarget.Render(dcActual.Finish(), new RenderOptions(Color.White));

        for (int y = 0; y < 100; y++)
        {
            var eRow = expectedTarget.Bitmap.GetRow(y);
            var aRow = actualTarget.Bitmap.GetRow(y);
            for (int x = 0; x < 120 * 4; x++)
                Assert.InRange(Math.Abs(eRow[x] - aRow[x]), 0, 1);
        }
    }

    [Fact]
    public void Software_PerspectiveLayer_RotateY45_ProducesTrapezoidAndPerspectiveCorrectedMidpoint()
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(200, 200), 1.0);

        // 局部 100×100 方块（左半红、右半蓝），绕中心 (100, 100) 沿 Y 轴旋转 45° + 透视 d=300
        var bounds = new Rect(50, 50, 100, 100);
        var transform = CreatePerspectiveRotateY(100f, 100f, MathF.PI / 4f, 300f);

        var dc = new DrawingContext();
        dc.PushPerspectiveLayer(transform, new LayerOptions(1f, BlendMode.SrcOver, bounds));
        dc.FillRect(new Rect(50, 50, 50, 100), Color.Parse("#ff0000"));
        dc.FillRect(new Rect(100, 50, 50, 100), Color.Parse("#0000ff"));
        dc.PopLayer();

        target.Render(dc.Finish(), new RenderOptions(Color.Transparent));

        // 统计左侧列 (x=70) 与右侧列 (x=130) 的非透明垂直覆盖高度：左侧更靠近观察者（w < 1），高度应明显大于右侧
        int leftSpan = CountNonTransparentInColumn(target.Bitmap, 70);
        int rightSpan = CountNonTransparentInColumn(target.Bitmap, 130);
        Assert.True(leftSpan > 80, $"Expected left edge height > 80, got {leftSpan}");
        Assert.True(rightSpan > 50, $"Expected right edge height > 50, got {rightSpan}");
        Assert.True(leftSpan > rightSpan + 10, $"Expected trapezoid (leftSpan={leftSpan} > rightSpan={rightSpan} + 10)");

        // 颜色验证：左侧采样点应偏红，右侧采样点应偏蓝
        var leftPx = ReadPixel(target.Bitmap, 75, 100);
        var rightPx = ReadPixel(target.Bitmap, 125, 100);
        Assert.True(leftPx.R > 0.9f && leftPx.B < 0.1f && leftPx.A > 0.9f);
        Assert.True(rightPx.B > 0.9f && rightPx.R < 0.1f && rightPx.A > 0.9f);
    }

    static int CountNonTransparentInColumn(Bitmap bmp, int x)
    {
        int count = 0;
        for (int y = 0; y < bmp.Height; y++)
            if (ReadPixel(bmp, x, y).A > 0.5f) count++;
        return count;
    }

    [Fact]
    public void Software_PerspectiveLayer_BackfaceHidden_CullsBackfaceAndShowsFrontWhenDisabled()
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        var bounds = new Rect(20, 20, 80, 80);
        // 绕 Y 轴旋转 180°（背面朝前）
        var flipY = CreatePerspectiveRotateY(60f, 60f, MathF.PI, 400f);

        // BackfaceHidden = true -> 跳过绘制，背景保持透明
        using (var hiddenTarget = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(120, 120), 1.0))
        {
            var dc = new DrawingContext();
            dc.PushPerspectiveLayer(flipY, new LayerOptions(1f, BlendMode.SrcOver, bounds), backfaceHidden: true);
            dc.FillRect(bounds, Color.Parse("#22c55e"));
            dc.PopLayer();
            hiddenTarget.Render(dc.Finish(), new RenderOptions(Color.Transparent));

            var center = ReadPixel(hiddenTarget.Bitmap, 60, 60);
            Assert.Equal(0f, center.A);
        }

        // BackfaceHidden = false -> 正常绘制且水平翻转（左半红翻到右边，右半蓝翻到左边）
        using (var visibleTarget = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(120, 120), 1.0))
        {
            var dc = new DrawingContext();
            dc.PushPerspectiveLayer(flipY, new LayerOptions(1f, BlendMode.SrcOver, bounds), backfaceHidden: false);
            dc.FillRect(new Rect(20, 20, 40, 80), Color.Parse("#ff0000"));
            dc.FillRect(new Rect(60, 20, 40, 80), Color.Parse("#0000ff"));
            dc.PopLayer();
            visibleTarget.Render(dc.Finish(), new RenderOptions(Color.Transparent));

            var leftPx = ReadPixel(visibleTarget.Bitmap, 35, 60);
            var rightPx = ReadPixel(visibleTarget.Bitmap, 85, 60);
            Assert.True(leftPx.B > 0.9f && leftPx.R < 0.1f, $"Expected blue on left after 180° flip, got {leftPx}");
            Assert.True(rightPx.R > 0.9f && rightPx.B < 0.1f, $"Expected red on right after 180° flip, got {rightPx}");
        }
    }

    [Fact]
    public void Software_PerspectiveLayer_NearPlaneCrossing_ClipsSafelyWithoutCrash()
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(200, 200), 1.0);

        // 极近视距 d=30 + 绕 Y 轴 60°，左半顶点 w < 0（跨过观察者近平面），右半顶点 w > 0
        var bounds = new Rect(20, 40, 160, 120);
        var transform = CreatePerspectiveRotateY(100f, 100f, MathF.PI / 3f, 30f);

        var dc = new DrawingContext();
        dc.PushPerspectiveLayer(transform, new LayerOptions(1f, BlendMode.SrcOver, bounds));
        dc.FillRect(bounds, Color.Parse("#3b82f6"));
        dc.PopLayer();

        // 绝不抛异常，且可见的右半部分仍有正常像素输出
        target.Render(dc.Finish(), new RenderOptions(Color.Transparent));
        int drawn = 0;
        for (int y = 0; y < 200; y++)
            for (int x = 0; x < 200; x++)
                if (ReadPixel(target.Bitmap, x, y).A > 0.5f) drawn++;
        Assert.True(drawn > 100, $"Expected visible clipped pixels, got {drawn}");
    }

    [Fact]
    public void Software_PerspectiveLayer_OpacityClipAndBlendMode_IntegratedCorrectly()
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(120, 120), 1.0);

        var bounds = new Rect(10, 10, 100, 100);
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 120, 120), Color.White);
        dc.Save();
        dc.ClipRect(new Rect(20, 20, 40, 80));
        dc.PushPerspectiveLayer(Matrix4x4.Identity, new LayerOptions(0.5f, BlendMode.SrcOver, bounds));
        dc.FillRect(bounds, Color.Parse("#ff0000"));
        dc.PopLayer();
        dc.Restore();

        target.Render(dc.Finish(), new RenderOptions(Color.White));

        // 裁剪区域内：白底上 50% 红 -> R ≈ 1.0, G ≈ 0.5, B ≈ 0.5
        var inside = ReadPixel(target.Bitmap, 40, 60);
        Assert.InRange(inside.R, 0.98f, 1f);
        Assert.InRange(inside.G, 0.48f, 0.52f);
        Assert.InRange(inside.B, 0.48f, 0.52f);

        // 裁剪区域外（仍在 bounds 内）：应保持纯白
        var outside = ReadPixel(target.Bitmap, 80, 60);
        Assert.InRange(outside.R, 0.99f, 1f);
        Assert.InRange(outside.G, 0.99f, 1f);
        Assert.InRange(outside.B, 0.99f, 1f);
    }

    [Fact]
    public void Software_PerspectiveLayer_RoundClipMultiplyBlendAndHiDpiScale_WorkTogether()
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(200, 200), 2.0);

        var bounds = new Rect(10, 10, 80, 80);
        var dc = new DrawingContext();
        // 外层 PushLayer 嵌套 PushPerspectiveLayer（检验 LayerIsolation 配对与圆角裁剪蒙版 + Multiply）
        dc.PushLayer(new LayerOptions(1f, BlendMode.SrcOver, null));
        // 组内底色纯绿 (#00ff00)
        dc.FillRect(new Rect(0, 0, 100, 100), Color.Parse("#00ff00"));
        dc.Save();
        dc.ClipRoundRect(new RoundRect(new Rect(10, 10, 80, 80), 20));
        dc.PushPerspectiveLayer(Matrix4x4.Identity, new LayerOptions(1f, BlendMode.Multiply, bounds));
        // 红色 (#ff0000) Multiply 绿色 (#00ff00) = 黑色 (#000000)
        dc.FillRect(bounds, Color.Parse("#ff0000"));
        dc.PopLayer();
        dc.Restore();
        dc.PopLayer();

        target.Render(dc.Finish(), new RenderOptions(Color.Transparent));

        // 中心 (100, 100)（逻辑 50,50）：在圆角内，红 Multiply 绿 = 黑
        var center = ReadPixel(target.Bitmap, 100, 100);
        Assert.InRange(center.R, 0f, 0.02f);
        Assert.InRange(center.G, 0f, 0.02f);
        Assert.InRange(center.A, 0.98f, 1f);

        // 圆角外角点 (22, 22)（逻辑 11,11，位于半径 20 圆角之外）：被圆角蒙版裁掉，保持底色纯绿
        var corner = ReadPixel(target.Bitmap, 22, 22);
        Assert.InRange(corner.G, 0.98f, 1f);
        Assert.InRange(corner.R, 0f, 0.02f);
    }

    // ---------------------------------------------------------------- 软件后端：DrawGpuSurface

    [Fact]
    public void Software_DrawGpuSurface_DrawsSoftwareFallbackAndNotifiesConsumed()
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        Assert.Null(backend.GetFeature<GpuInteropFeature>());

        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(80, 80), 1.0);
        using var surface = new GpuSurface();
        using var fallback = MakeSolidBitmap(16, 16, Color.Parse("#10b981"));

        // 无帧时透明跳过不报错
        var dcEmpty = new DrawingContext();
        dcEmpty.DrawGpuSurface(surface, new Rect(10, 10, 40, 40));
        target.Render(dcEmpty.Finish(), new RenderOptions(Color.Transparent));
        Assert.Equal(0f, ReadPixel(target.Bitmap, 25, 25).A);

        // 提交外部纹理回调 + 软件兜底位图：软件后端走 DrawImage 路径并在绘制后触发 onConsumed
        int consumed = 0;
        using var fakeImported = new DummyImportedTexture(new PixelSize(16, 16));
        surface.Present(fakeImported, default, () => consumed++);
        surface.PresentSoftwareFallback(fallback);

        var dc = new DrawingContext();
        dc.DrawGpuSurface(surface, new Rect(10, 10, 40, 40), ImageSampling.Nearest, opacity: 0.5f);
        target.Render(dc.Finish(), new RenderOptions(Color.Black));

        Assert.Equal(1, consumed);
        var center = ReadPixel(target.Bitmap, 30, 30);
        // 50% #10b981 叠在黑底上：G 通道约 0.5 * (185/255) ≈ 0.36
        Assert.InRange(center.G, 0.33f, 0.40f);
        Assert.InRange(center.R, 0.02f, 0.06f);
        // 区域外仍为黑底
        var outer = ReadPixel(target.Bitmap, 5, 5);
        Assert.Equal(0f, outer.G);
    }

    sealed class DummyImportedTexture(PixelSize size) : ImportedGpuTexture
    {
        public override PixelSize Size => size;
        public override ExternalGpuPixelFormat Format => ExternalGpuPixelFormat.Rgba8Unorm;
        public override bool TopLeftOrigin => true;
        public override bool IsPremultiplied => true;
        public override bool IsValid => true;
        public override void Dispose() { }
    }

    // ---------------------------------------------------------------- GPU 后端 Mock 设备

    sealed class MockGpuTexture(int w, int h, GpuTextureFormat f, GpuTextureUsage u, string? label = null) : GpuTexture(w, h, f, u)
    {
        public string? Label { get; } = label;
        protected override void Release() { }
    }

    sealed class MockGpuBuffer(byte[] data) : GpuBuffer(data.Length)
    {
        public byte[] Data { get; } = data;
        protected override void Release() { }
    }

    sealed class MockSubmission : GpuSubmission
    {
        public override bool IsCompleted => true;
        public override void Wait() { }
        public override TimeSpan? GpuTime => null;
    }

    sealed class RecordedDraw
    {
        public GpuTexture Target = null!;
        public GpuPipelineKind Pipeline;
        public GpuBlendState Blend;
        public int FirstInstance;
        public int InstanceCount;
        public GpuTexture?[] Textures = new GpuTexture?[4];
        public byte[]? InstanceBufferData;
        public int InstanceBufferOffset;
        public int InstanceBufferLength;
    }

    sealed class MockRenderPass(
        GpuTexture target,
        List<RecordedDraw> draws,
        List<string> events) : GpuRenderPass
    {
        GpuPipelineKind _pipeline;
        GpuBlendState _blend;
        readonly GpuTexture?[] _textures = new GpuTexture?[4];
        GpuBufferRange _instanceBuffer;

        public override GpuTexture Target => target;
        public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend) { _pipeline = kind; _blend = blend; }
        public override void SetScissor(PixelRect rect) { }
        public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest)
        {
            if ((uint)slot < (uint)_textures.Length) _textures[slot] = texture;
        }
        public override void SetBuffer(int slot, in GpuBufferRange range)
        {
            if (slot == GpuQuadUniforms.InstanceSlot) _instanceBuffer = range;
        }
        public override void SetUniforms(int slot, ReadOnlySpan<byte> data) { }
        public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance)
        {
            events.Add($"Draw:{_pipeline}");
            draws.Add(new RecordedDraw
            {
                Target = target,
                Pipeline = _pipeline,
                Blend = _blend,
                FirstInstance = firstInstance,
                InstanceCount = instanceCount,
                Textures = (GpuTexture?[])_textures.Clone(),
                InstanceBufferData = (_instanceBuffer.Buffer as MockGpuBuffer)?.Data,
                InstanceBufferOffset = _instanceBuffer.Offset,
                InstanceBufferLength = _instanceBuffer.Length,
            });
        }
        public override void End() => events.Add("EndPass");
    }

    sealed class MockCommandList(MockGpuDevice device) : GpuCommandList
    {
        public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256)
        {
            var copy = data.ToArray();
            return new GpuBufferRange(new MockGpuBuffer(copy), 0, copy.Length);
        }

        public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes)
            => device.TextureUploads.Add((texture, region));

        public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY) { }

        public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc)
        {
            device.Events.Add("BeginPass");
            return new MockRenderPass(desc.Target, device.Draws, device.Events);
        }

        public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect) => throw new NotSupportedException();
        public override void Present(GpuSwapchain swapchain) { }

        public override bool AcquireExternalSync(GpuTexture texture, in ExternalGpuFrameSync sync)
        {
            device.Events.Add("AcquireExternalSync");
            device.AcquiredSyncs.Add((texture, sync));
            return device.AcquireSyncResult;
        }

        public override void ReleaseExternalSync(GpuTexture texture, in ExternalGpuFrameSync sync)
        {
            device.Events.Add("ReleaseExternalSync");
            device.ReleasedSyncs.Add((texture, sync));
        }

        public override GpuSubmission Submit()
        {
            device.Events.Add("Submit");
            device.SubmitCount++;
            return new MockSubmission();
        }

        public override void Dispose() { }
    }

    sealed class MockGpuDevice : GpuDevice
    {
        readonly GpuDeviceInteropInfo? _interopInfo;

        public MockGpuDevice(GpuCapabilities? capabilities = null, GpuDeviceInteropInfo? interopInfo = null)
        {
            Capabilities = capabilities ?? new GpuCapabilities(4096, false, supportsPerspectiveQuad: true);
            _interopInfo = interopInfo;
        }

        public bool AcquireSyncResult { get; set; } = true;
        public List<RecordedDraw> Draws { get; } = new();
        public List<string> Events { get; } = new();
        public List<(GpuTexture Texture, ExternalGpuFrameSync Sync)> AcquiredSyncs { get; } = new();
        public List<(GpuTexture Texture, ExternalGpuFrameSync Sync)> ReleasedSyncs { get; } = new();
        public List<(GpuTexture Texture, PixelRect Region)> TextureUploads { get; } = new();
        public int SubmitCount { get; set; }

        public override string Name => "MockGpu";
        public override string Api => "MockApi";
        public override GpuCapabilities Capabilities { get; }

        public override GpuDeviceInteropInfo? GetInteropInfo() => _interopInfo;

        public override GpuTexture ImportExternalTexture(in ExternalGpuTextureDesc desc)
        {
            var fmt = desc.Format switch
            {
                ExternalGpuPixelFormat.Bgra8Unorm => GpuTextureFormat.Bgra8Unorm,
                ExternalGpuPixelFormat.Rgba16Float => GpuTextureFormat.Rgba16Float,
                _ => GpuTextureFormat.Rgba8Unorm,
            };
            return new MockGpuTexture(desc.Width, desc.Height, fmt, GpuTextureUsage.Sampled, $"External:{desc.Handle}");
        }

        public void TriggerDeviceLost() => OnDeviceLost();

        public override GpuTexture CreateTexture(in GpuTextureDesc desc) =>
            new MockGpuTexture(desc.Width, desc.Height, desc.Format, desc.Usage, desc.Label);

        public override GpuSwapchain CreateSwapchain(NativeSurface surface) => throw new NotSupportedException();
        public override GpuCommandList BeginCommands() => new MockCommandList(this);
        public override void WaitIdle() { }
        public override void Dispose() { }
    }

    static GpuDeviceInteropInfo DefaultInteropInfo() =>
        new(
            new[] { ExternalGpuHandleKind.IOSurface, ExternalGpuHandleKind.DxgiNtHandle },
            new[] { ExternalGpuSyncKind.MetalSharedEvent, ExternalGpuSyncKind.DxgiKeyedMutex },
            adapterLuid: new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 },
            nativeDeviceHandle: (nint)0x1234);

    // ---------------------------------------------------------------- GPU 后端：GpuInteropFeature 与 ImportTexture

    [Fact]
    public void GpuBackend_GetFeature_ReturnsNullWhenUnsupportedAndValidFeatureWhenSupported()
    {
        using var unsupportedDevice = new MockGpuDevice(interopInfo: null);
        using var unsupportedBackend = new GpuRenderBackend(unsupportedDevice);
        Assert.Null(unsupportedBackend.GetFeature<GpuInteropFeature>());

        var info = DefaultInteropInfo();
        using var device = new MockGpuDevice(new GpuCapabilities(2048, false, supportsPerspectiveQuad: true), info);
        using var backend = new GpuRenderBackend(device);

        var feature = backend.GetFeature<GpuInteropFeature>();
        Assert.NotNull(feature);
        Assert.Same(feature, backend.GetFeature<GpuInteropFeature>());
        Assert.Equal("MockApi", feature!.BackendApi);
        Assert.True(feature.IsAvailable);
        Assert.Equal(info.SupportedHandleKinds, feature.SupportedHandleKinds);
        Assert.Equal(info.SupportedSyncKinds, feature.SupportedSyncKinds);
        Assert.Equal((nint)0x1234, feature.NativeDeviceHandle);
        Assert.Equal(8, feature.AdapterLuid.Length);

        // 参数校验：HandleKind=None、Handle=0、宽高<=0 或 > MaxTextureSize 均抛出 GpuInteropException
        Assert.Throws<GpuInteropException>(() => feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.None,
            Handle = (nint)0x100,
            Width = 64,
            Height = 64,
        }));
        Assert.Throws<GpuInteropException>(() => feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = 0,
            Width = 64,
            Height = 64,
        }));
        Assert.Throws<GpuInteropException>(() => feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = (nint)0x100,
            Width = 0,
            Height = 64,
        }));
        Assert.Throws<GpuInteropException>(() => feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = (nint)0x100,
            Width = 2049,
            Height = 64,
        }));

        // 合法导入
        using var tex = feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = (nint)0xBEEF,
            Width = 320,
            Height = 240,
            Format = ExternalGpuPixelFormat.Bgra8Unorm,
            TopLeftOrigin = false,
            IsPremultiplied = false,
        });
        Assert.Equal(new PixelSize(320, 240), tex.Size);
        Assert.Equal(ExternalGpuPixelFormat.Bgra8Unorm, tex.Format);
        Assert.False(tex.TopLeftOrigin);
        Assert.False(tex.IsPremultiplied);
        Assert.True(tex.IsValid);
    }

    [Fact]
    public void GpuBackend_ContextLost_InvalidatesImportedTexturesAndFiresEvent()
    {
        using var device = new MockGpuDevice(interopInfo: DefaultInteropInfo());
        using var backend = new GpuRenderBackend(device);
        var feature = backend.GetFeature<GpuInteropFeature>()!;

        using var tex = feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = (nint)0xCAFE,
            Width = 128,
            Height = 128,
            TopLeftOrigin = true,
            IsPremultiplied = true,
        });

        int lostCount = 0;
        int invalidatedCount = 0;
        bool texValidInHandler = true, availableInHandler = true;
        feature.ContextLost += () =>
        {
            lostCount++;
            texValidInHandler = tex.IsValid;
            availableInHandler = feature.IsAvailable;
        };
        feature.ResourcesInvalidated += () => invalidatedCount++;
        Assert.True(tex.IsValid);
        Assert.True(feature.IsAvailable);

        // 模拟设备丢失触发 InvalidateDeviceResources
        device.TriggerDeviceLost();

        Assert.Equal(1, lostCount);
        Assert.Equal(0, invalidatedCount);
        // 处理器运行时导入纹理已失效、互操作已不可用
        Assert.False(texValidInHandler);
        Assert.False(availableInHandler);
        Assert.False(feature.IsAvailable);
        Assert.False(tex.IsValid);

        // 丢失后再次导入应抛出异常
        Assert.Throws<GpuInteropException>(() => feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = (nint)0xCAFE,
            Width = 64,
            Height = 64,
        }));
    }

    [Fact]
    public void GpuBackend_InvalidateDeviceResources_KeepsInteropUsableForNewImports()
    {
        using var device = new MockGpuDevice(interopInfo: DefaultInteropInfo());
        using var backend = new GpuRenderBackend(device);
        var feature = backend.GetFeature<GpuInteropFeature>()!;

        using var first = feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = (nint)0xCAFE,
            Width = 128,
            Height = 128,
        });

        int lostCount = 0;
        int invalidatedCount = 0;
        bool firstValidInHandler = true;
        feature.ContextLost += () => lostCount++;
        feature.ResourcesInvalidated += () =>
        {
            invalidatedCount++;
            firstValidInHandler = first.IsValid;
        };
        backend.InvalidateDeviceResources();

        // 资源重建不是设备丢失：不触发 ContextLost，但要通知使用方重新导入
        Assert.Equal(0, lostCount);
        Assert.Equal(1, invalidatedCount);
        Assert.False(firstValidInHandler);
        Assert.True(feature.IsAvailable);
        Assert.False(first.IsValid);

        using var second = feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = (nint)0xCAFF,
            Width = 64,
            Height = 64,
        });
        Assert.True(second.IsValid);
    }

    [Fact]
    public void GpuBackend_Dispose_FiresContextLost()
    {
        using var device = new MockGpuDevice(interopInfo: DefaultInteropInfo());
        var backend = new GpuRenderBackend(device);
        var feature = backend.GetFeature<GpuInteropFeature>()!;

        int lostCount = 0;
        int invalidatedCount = 0;
        feature.ContextLost += () => lostCount++;
        feature.ResourcesInvalidated += () => invalidatedCount++;

        backend.Dispose();

        Assert.Equal(1, lostCount);
        Assert.Equal(0, invalidatedCount);
        Assert.False(feature.IsAvailable);

        backend.Dispose();
        Assert.Equal(1, lostCount);
    }

    [Fact]
    public void GpuBackend_ResourcesInvalidated_IsNotRaisedAfterContextLost()
    {
        using var device = new MockGpuDevice(interopInfo: DefaultInteropInfo());
        using var backend = new GpuRenderBackend(device);
        var feature = backend.GetFeature<GpuInteropFeature>()!;

        int invalidatedCount = 0;
        feature.ResourcesInvalidated += () => invalidatedCount++;

        device.TriggerDeviceLost();
        backend.InvalidateDeviceResources();

        Assert.Equal(0, invalidatedCount);
        Assert.False(feature.IsAvailable);
    }

    // ---------------------------------------------------------------- GPU 后端：DrawGpuSurface

    [Fact]
    public void GpuBackend_DrawGpuSurface_SyncsFlipsVSetsUnpremultipliedAndNotifiesConsumedAfterSubmit()
    {
        using var device = new MockGpuDevice(interopInfo: DefaultInteropInfo());
        using var backend = new GpuRenderBackend(device);
        using var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(new PixelSize(200, 200), 1.0);
        var feature = backend.GetFeature<GpuInteropFeature>()!;

        // OpenGL 风格外部纹理：TopLeftOrigin=false（需翻转 V 轴）、IsPremultiplied=false（需置位 Unpremultiplied）
        using var imported = feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = (nint)0x42,
            Width = 100,
            Height = 80,
            Format = ExternalGpuPixelFormat.Rgba8Unorm,
            TopLeftOrigin = false,
            IsPremultiplied = false,
        });

        using var surface = feature.CreateSurface();
        var sync = new ExternalGpuFrameSync
        {
            Kind = ExternalGpuSyncKind.MetalSharedEvent,
            SyncHandle = (nint)0x777,
            AcquireKey = 10,
            ReleaseKey = 11,
            TimeoutMs = 16,
        };

        int consumedCount = 0;
        int submitCountAtConsumed = -1;
        surface.Present(imported, sync, () =>
        {
            consumedCount++;
            submitCountAtConsumed = device.SubmitCount;
        });

        var dc = new DrawingContext();
        dc.DrawGpuSurface(surface, new Rect(10, 20, 100, 80), ImageSampling.Linear, opacity: 0.75f);
        target.Render(dc.Finish(), new RenderOptions(Color.Transparent));

        // 1. 验证 Acquire -> BeginPass -> Draw -> EndPass -> Release -> Submit 顺序
        int acquireIdx = device.Events.IndexOf("AcquireExternalSync");
        int beginIdx = device.Events.IndexOf("BeginPass");
        int endIdx = device.Events.LastIndexOf("EndPass");
        int releaseIdx = device.Events.IndexOf("ReleaseExternalSync");
        int submitIdx = device.Events.IndexOf("Submit");
        Assert.True(acquireIdx >= 0 && acquireIdx < beginIdx, "AcquireExternalSync must happen before BeginPass");
        Assert.True(endIdx < releaseIdx && releaseIdx < submitIdx, "ReleaseExternalSync must happen after EndPass and before Submit");

        // 2. 验证同步参数透传与 Submit 后触发 onConsumed
        Assert.Single(device.AcquiredSyncs);
        Assert.Single(device.ReleasedSyncs);
        Assert.Equal(10ul, device.AcquiredSyncs[0].Sync.AcquireKey);
        Assert.Equal(11ul, device.ReleasedSyncs[0].Sync.ReleaseKey);
        Assert.Equal(1, consumedCount);
        Assert.Equal(1, submitCountAtConsumed); // Submit 后触发

        // 3. 验证绘制实例的 V 轴翻转与 Unpremultiplied 标志
        var extDraw = Assert.Single(device.Draws);
        Assert.Same(device.AcquiredSyncs[0].Texture, extDraw.Textures[GpuQuadUniforms.GradientTextureSlot]);
        var instances = MemoryMarshal.Cast<byte, GpuQuadInstance>(extDraw.InstanceBufferData);
        var q = instances[extDraw.FirstInstance];
        Assert.Equal(QuadShape.Rect, q.Kinds.Shape);
        Assert.Equal(QuadPaint.Image, q.Kinds.Paint & 0xFu);
        Assert.NotEqual(0u, q.Kinds.Paint & QuadPaint.Unpremultiplied);
        Assert.Equal(1u, (q.Kinds.Paint >> QuadPaint.SpreadShift) & 0xFu); // Linear
        Assert.Equal(0.75f, q.Paint1.W, 1e-5f);

        // V 轴翻转检查：Dst=[10..110]x[20..100], h=80 -> devY=20 映射到 v=80，devY=100 映射到 v=0
        float vAtTop = q.Paint1.X * 10f + q.Paint1.Y * 20f + q.Paint1.Z;
        float vAtBottom = q.Paint1.X * 10f + q.Paint1.Y * 100f + q.Paint1.Z;
        Assert.Equal(80f, vAtTop, 1e-4f);
        Assert.Equal(0f, vAtBottom, 1e-4f);
    }

    [Fact]
    public void GpuBackend_DrawGpuSurface_SyncTimeoutSkipsSurfaceAndReportsDegradation()
    {
        using var device = new MockGpuDevice(interopInfo: DefaultInteropInfo()) { AcquireSyncResult = false };
        using var backend = new GpuRenderBackend(device);
        var degradations = new List<string>();
        backend.Degraded += degradations.Add;

        using var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(new PixelSize(100, 100), 1.0);
        var feature = backend.GetFeature<GpuInteropFeature>()!;
        using var imported = feature.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DxgiNtHandle,
            Handle = (nint)0x99,
            Width = 64,
            Height = 64,
            TopLeftOrigin = true,
            IsPremultiplied = true,
        });
        using var surface = feature.CreateSurface();
        int consumed = 0;
        surface.Present(imported, new ExternalGpuFrameSync { Kind = ExternalGpuSyncKind.DxgiKeyedMutex }, () => consumed++);

        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 20, 20), Color.Parse("#ff0000"));
        dc.DrawGpuSurface(surface, new Rect(30, 30, 50, 50));
        target.Render(dc.Finish(), new RenderOptions(Color.Transparent));

        // 外部表面被跳过且不调用 Release / onConsumed，普通矩形仍正常绘制，并上报降级
        Assert.Single(device.AcquiredSyncs);
        Assert.Empty(device.ReleasedSyncs);
        Assert.Equal(0, consumed);
        Assert.NotEmpty(degradations);
        Assert.Single(device.Draws); // 仅有 FillRect 的绘制，外部表面未发射
    }

    [Fact]
    public void GpuBackend_DrawGpuSurface_FallsBackToSoftwareBitmapWhenNoValidGpuTexture()
    {
        using var device = new MockGpuDevice(interopInfo: null);
        using var backend = new GpuRenderBackend(device);
        using var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(new PixelSize(100, 100), 1.0);
        using var surface = new GpuSurface();
        using var fallback = MakeSolidBitmap(16, 16, Color.Parse("#f59e0b"));

        int consumed = 0;
        using var foreignTex = new DummyImportedTexture(new PixelSize(16, 16));
        surface.Present(foreignTex, default, () => consumed++);
        surface.PresentSoftwareFallback(fallback);

        var dc = new DrawingContext();
        dc.DrawGpuSurface(surface, new Rect(10, 10, 32, 32));
        target.Render(dc.Finish(), new RenderOptions(Color.Transparent));

        Assert.Empty(device.AcquiredSyncs);
        Assert.Equal(1, consumed);
        // 至少有 placeholder + 位图上传，且绘制了 QuadPaint.Image 实例
        Assert.True(device.TextureUploads.Count >= 2);
        var draw = Assert.Single(device.Draws);
        var instances = MemoryMarshal.Cast<byte, GpuQuadInstance>(draw.InstanceBufferData);
        Assert.Equal(QuadPaint.Image, instances[draw.FirstInstance].Kinds.Paint & 0xFu);
    }

    // ---------------------------------------------------------------- GPU 后端：PushPerspectiveLayer

    [Fact]
    public void GpuBackend_PushPerspectiveLayer_EmitsAccuratePerspectiveQuadInstance()
    {
        using var device = new MockGpuDevice(new GpuCapabilities(4096, false, supportsPerspectiveQuad: true));
        using var backend = new GpuRenderBackend(device);
        using var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(new PixelSize(200, 200), 1.0);

        var bounds = new Rect(50, 50, 100, 100);
        var transform = CreatePerspectiveRotateY(100f, 100f, MathF.PI / 4f, 400f);

        var dc = new DrawingContext();
        dc.PushPerspectiveLayer(transform, new LayerOptions(0.8f, BlendMode.SrcOver, bounds));
        dc.FillRect(bounds, Color.Parse("#6366f1"));
        dc.PopLayer();

        target.Render(dc.Finish(), new RenderOptions(Color.Transparent));

        var perspDraw = Assert.Single(device.Draws, d => d.Pipeline == GpuPipelineKind.PerspectiveQuad);
        Assert.Equal(1, perspDraw.InstanceCount);
        Assert.Equal(GpuBlendState.PremultipliedOver, perspDraw.Blend);
        Assert.NotNull(perspDraw.Textures[GpuQuadUniforms.CoverageTextureSlot]);
        Assert.NotNull(perspDraw.InstanceBufferData);

        var perspInstances = MemoryMarshal.Cast<byte, GpuPerspectiveQuadInstance>(perspDraw.InstanceBufferData);
        var pq = perspInstances[perspDraw.FirstInstance];

        // 验证四个顶点与期望的齐次投影完全一致（0=TL, 1=TR, 2=BL, 3=BR）
        static Vector4 ExpectedCorner(float x, float y, float u, in Matrix4x4 m) =>
            new(
                x * m.M11 + y * m.M21 + m.M41,
                x * m.M12 + y * m.M22 + m.M42,
                u,
                x * m.M14 + y * m.M24 + m.M44);

        AssertVector4Close(ExpectedCorner(50, 50, 0, in transform), pq.V0);
        AssertVector4Close(ExpectedCorner(150, 50, 100, in transform), pq.V1);
        AssertVector4Close(ExpectedCorner(50, 150, 0, in transform), pq.V2);
        AssertVector4Close(ExpectedCorner(150, 150, 100, in transform), pq.V3);
        AssertVector4Close(new Vector4(0, 0, 100, 100), pq.VCoord);
        AssertVector4Close(new Vector4(0, 0, 99, 99), pq.TexClamp);
        Assert.Equal(0.8f, pq.Params.X, 1e-5f);
        Assert.Equal(0f, pq.Params.Y); // SrcOver
        Assert.Equal(1f, pq.Params.Z); // Bilinear
        Assert.Equal(1f, pq.Params.W); // AA on
    }

    [Fact]
    public void GpuBackend_PushPerspectiveLayer_BackfaceCullingAndNearPlaneClipAndUnsupportedFallback()
    {
        // 1. BackfaceHidden = true 且绕 Y 轴 180° -> 不发射 PerspectiveQuad
        using (var device = new MockGpuDevice(new GpuCapabilities(4096, false, supportsPerspectiveQuad: true)))
        using (var backend = new GpuRenderBackend(device))
        using (var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(new PixelSize(200, 200), 1.0))
        {
            var bounds = new Rect(40, 40, 80, 80);
            var flip = CreatePerspectiveRotateY(80f, 80f, MathF.PI, 400f);
            var dc = new DrawingContext();
            dc.PushPerspectiveLayer(flip, new LayerOptions(1f, BlendMode.SrcOver, bounds), backfaceHidden: true);
            dc.FillRect(bounds, Color.Parse("#ff0000"));
            dc.PopLayer();
            target.Render(dc.Finish(), new RenderOptions(Color.Transparent));

            Assert.DoesNotContain(device.Draws, d => d.Pipeline == GpuPipelineKind.PerspectiveQuad);
        }

        // 2. 跨近平面裁剪：所有发射的顶点均满足 w >= 1e-4f
        using (var device = new MockGpuDevice(new GpuCapabilities(4096, false, supportsPerspectiveQuad: true)))
        using (var backend = new GpuRenderBackend(device))
        using (var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(new PixelSize(200, 200), 1.0))
        {
            var bounds = new Rect(20, 40, 160, 120);
            var nearCross = CreatePerspectiveRotateY(100f, 100f, MathF.PI / 3f, 30f);
            var dc = new DrawingContext();
            dc.PushPerspectiveLayer(nearCross, new LayerOptions(1f, BlendMode.SrcOver, bounds));
            dc.FillRect(bounds, Color.Parse("#0000ff"));
            dc.PopLayer();
            target.Render(dc.Finish(), new RenderOptions(Color.Transparent));

            var perspDraw = Assert.Single(device.Draws, d => d.Pipeline == GpuPipelineKind.PerspectiveQuad);
            Assert.True(perspDraw.InstanceCount >= 1);
            var perspInstances = MemoryMarshal.Cast<byte, GpuPerspectiveQuadInstance>(perspDraw.InstanceBufferData);
            for (int i = 0; i < perspDraw.InstanceCount; i++)
            {
                var q = perspInstances[perspDraw.FirstInstance + i];
                Assert.True(q.V0.W >= 1e-4f - 1e-7f);
                Assert.True(q.V1.W >= 1e-4f - 1e-7f);
                Assert.True(q.V2.W >= 1e-4f - 1e-7f);
                Assert.True(q.V3.W >= 1e-4f - 1e-7f);
            }
        }

        // 3. SupportsPerspectiveQuad = false -> 不崩溃、上报降级并安全回退为 2D 管线绘制
        using (var device = new MockGpuDevice(new GpuCapabilities(4096, false, supportsPerspectiveQuad: false)))
        using (var backend = new GpuRenderBackend(device))
        using (var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(new PixelSize(200, 200), 1.0))
        {
            var degradations = new List<string>();
            backend.Degraded += degradations.Add;

            var bounds = new Rect(40, 40, 80, 80);
            var transform = CreatePerspectiveRotateY(80f, 80f, MathF.PI / 4f, 400f);
            var dc = new DrawingContext();
            dc.PushPerspectiveLayer(transform, new LayerOptions(1f, BlendMode.SrcOver, bounds));
            dc.FillRect(bounds, Color.Parse("#22c55e"));
            dc.PopLayer();
            target.Render(dc.Finish(), new RenderOptions(Color.Transparent));

            Assert.NotEmpty(degradations);
            Assert.DoesNotContain(device.Draws, d => d.Pipeline == GpuPipelineKind.PerspectiveQuad);
            Assert.Contains(device.Draws, d => ReferenceEquals(d.Target, target.Texture));
        }
    }

    [Fact]
    public void GpuBackend_PushPerspectiveLayer_SingleCornerNearClipSplitsIntoPentagonQuadsAndPreservesClipAndBlend()
    {
        using var device = new MockGpuDevice(new GpuCapabilities(4096, false, supportsPerspectiveQuad: true));
        using var backend = new GpuRenderBackend(device);
        using var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(new PixelSize(200, 200), 1.0);

        // 构造仅使单个角 (0, 0) 落入 w < 1e-4 的矩阵：w(x, y) = 0.01*x + 0.01*y - 0.5
        // (0,0)->-0.5 (<0), (100,0)->+0.5, (100,100)->+1.5, (0,100)->+0.5 => 裁剪后为五边形，拆为 2 个 GpuPerspectiveQuadInstance
        var singleCornerClip = Matrix4x4.Identity;
        singleCornerClip.M14 = 0.01f;
        singleCornerClip.M24 = 0.01f;
        singleCornerClip.M44 = -0.5f;

        var bounds = new Rect(0, 0, 100, 100);
        var dc = new DrawingContext();
        dc.Save();
        dc.ClipRoundRect(new RoundRect(new Rect(0, 0, 200, 200), 12));
        dc.PushPerspectiveLayer(singleCornerClip, new LayerOptions(0.9f, BlendMode.Multiply, bounds));
        dc.FillRect(bounds, Color.Parse("#ec4899"));
        dc.PopLayer();
        dc.Restore();

        target.Render(dc.Finish(), new RenderOptions(Color.White));

        var perspDraw = Assert.Single(device.Draws, d => d.Pipeline == GpuPipelineKind.PerspectiveQuad);
        Assert.Equal(2, perspDraw.InstanceCount);
        Assert.Equal(GpuBlendState.Replace, perspDraw.Blend);

        var perspInstances = MemoryMarshal.Cast<byte, GpuPerspectiveQuadInstance>(perspDraw.InstanceBufferData);
        var q0 = perspInstances[perspDraw.FirstInstance];
        var q1 = perspInstances[perspDraw.FirstInstance + 1];
        // 第二个实例为退化三角形编码（V2 == V3）
        Assert.Equal(q1.V2, q1.V3);
        Assert.Equal(q1.VCoord.Z, q1.VCoord.W);
        // 保留解析裁剪形状索引与 Multiply 混合模式
        Assert.True(q0.Clip.W > 0f);
        Assert.Equal((uint)BlendMode.Multiply + 1, q0.Params.Y);
        Assert.Equal(0.9f, q0.Params.X, 1e-5f);
    }

    static void AssertVector4Close(Vector4 expected, Vector4 actual, float eps = 1e-3f)
    {
        Assert.InRange(MathF.Abs(expected.X - actual.X), 0f, eps);
        Assert.InRange(MathF.Abs(expected.Y - actual.Y), 0f, eps);
        Assert.InRange(MathF.Abs(expected.Z - actual.Z), 0f, eps);
        Assert.InRange(MathF.Abs(expected.W - actual.W), 0f, eps);
    }
}
