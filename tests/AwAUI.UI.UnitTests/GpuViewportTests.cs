using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Interop;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 零拷贝 GPU 互操作视口（<see cref="GpuViewport"/> / <see cref="GpuViewportElement"/>）、
/// <see cref="UIHost"/> 帧驱动与 <see cref="HeadlessGpuInteropFeature"/> 的完整单元测试（design/33 D64–D65）。
/// </summary>
public sealed class GpuViewportTests
{
    static ExternalGpuTextureDesc ValidDesc(int width = 320, int height = 180, nint handle = 0x1001,
        ExternalGpuHandleKind kind = ExternalGpuHandleKind.IOSurface) => new()
    {
        HandleKind = kind,
        Handle = handle,
        Width = width,
        Height = height,
        Format = ExternalGpuPixelFormat.Rgba8Unorm,
        TopLeftOrigin = true,
        IsPremultiplied = true,
    };

    /// <summary>包装 <see cref="SoftwareRenderBackend"/> 并经 <see cref="GetFeature{T}"/> 暴露 <see cref="HeadlessGpuInteropFeature"/>。</summary>
    sealed class GpuInteropRenderBackend : RenderBackend
    {
        readonly SoftwareRenderBackend _inner = new();
        readonly HeadlessGpuInteropFeature _interop;

        public GpuInteropRenderBackend(HeadlessGpuInteropFeature interop) => _interop = interop;

        public override string Name => "HeadlessGpu";
        public override BackendCapabilities Capabilities => _inner.Capabilities | BackendCapabilities.Gpu;
        public override RenderTarget CreateRenderTarget(NativeSurface surface) => _inner.CreateRenderTarget(surface);
        public override RenderTarget CreateOffscreenTarget(PixelSize size, double scale) => _inner.CreateOffscreenTarget(size, scale);
        public override T? GetFeature<T>() where T : class => _interop as T ?? _inner.GetFeature<T>();

        public override void Dispose()
        {
            _inner.Dispose();
            base.Dispose();
        }
    }

    readonly record struct RecordedOp(DrawOp Op, DrawGpuSurfaceCmd? GpuCmd, GpuSurface? Surface, Rect? ClipRect, RoundRect? ClipRoundRect, Color? FillColor);

    static List<RecordedOp> CollectOps(DisplayList list)
    {
        var ops = new List<RecordedOp>();
        Walk(list, ops);
        return ops;
    }

    static void Walk(DisplayList list, List<RecordedOp> ops)
    {
        var r = list.GetReader();
        while (r.MoveNext())
        {
            switch (r.Op)
            {
                case DrawOp.DrawDisplayList:
                {
                    var child = r.GetResource<DisplayList>(r.Read<DrawDisplayListCmd>().DisplayListRef);
                    Walk(child, ops);
                    break;
                }
                case DrawOp.DrawGpuSurface:
                {
                    var cmd = r.Read<DrawGpuSurfaceCmd>();
                    ops.Add(new RecordedOp(r.Op, cmd, r.GetGpuSurface(in cmd), null, null, null));
                    break;
                }
                case DrawOp.ClipRect:
                {
                    var cmd = r.Read<ClipRectCmd>();
                    ops.Add(new RecordedOp(r.Op, null, null, cmd.Rect, null, null));
                    break;
                }
                case DrawOp.ClipRoundRect:
                {
                    var cmd = r.Read<ClipRoundRectCmd>();
                    ops.Add(new RecordedOp(r.Op, null, null, null, cmd.Shape, null));
                    break;
                }
                case DrawOp.FillRect:
                {
                    var cmd = r.Read<FillRectCmd>();
                    ops.Add(new RecordedOp(r.Op, null, null, null, null, cmd.Paint.Color));
                    break;
                }
                default:
                    ops.Add(new RecordedOp(r.Op, null, null, null, null, null));
                    break;
            }
        }
    }

    // ------------------------------------------------------------ 1. OnInteropReady（GPU 后端 + 软件后端）

    [Fact]
    public void Mount_fires_OnInteropReady_with_HeadlessGpuInteropFeature_injected_by_UIHost()
    {
        var platform = new HeadlessPlatform { DefaultScale = 2.0 };
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(400, 300) });
        var interop = new HeadlessGpuInteropFeature();
        using var backend = new GpuInteropRenderBackend(interop);
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);

        Assert.Same(interop, host.Root.GpuInterop);

        var readyEvents = new List<GpuViewportReadyEventArgs>();
        host.Mount(new GpuViewport
        {
            Id = "vp",
            Width = 160,
            Height = 90,
            OnInteropReady = e => readyEvents.Add(e),
        });

        Assert.Single(readyEvents);
        var ready = readyEvents[0];
        Assert.Equal("gpu-viewport", ready.Element.Tag);
        Assert.Same(interop, ready.Interop);
        Assert.NotNull(ready.Surface);
        Assert.Same(ready.Surface, ready.Element.Surface);
        Assert.Equal(new PixelSize(320, 180), ready.PixelSize);
        Assert.Single(interop.CreatedSurfaces);
        Assert.Same(ready.Surface, interop.CreatedSurfaces[0]);
    }

    [Fact]
    public void Mount_fires_OnInteropReady_with_null_Interop_on_software_backend_for_fallback()
    {
        var platform = new HeadlessPlatform { DefaultScale = 1.0 };
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(400, 300) });
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);

        Assert.Null(host.Root.GpuInterop);

        GpuViewportReadyEventArgs? ready = null;
        using var fallback = new Bitmap(new PixelSize(120, 80));
        host.Mount(new GpuViewport
        {
            Id = "vp",
            Width = 120,
            Height = 80,
            OnInteropReady = e =>
            {
                ready = e;
                Assert.Null(e.Interop);
                e.Surface.PresentSoftwareFallback(fallback);
            },
        });

        Assert.NotNull(ready);
        Assert.Null(ready!.Interop);
        Assert.NotNull(ready.Surface);
        Assert.Equal(new PixelSize(120, 80), ready.PixelSize);

        var ops = CollectOps(host.Pipeline.Frame);
        var gpuOp = Assert.Single(ops, o => o.Op == DrawOp.DrawGpuSurface);
        Assert.Same(ready.Surface, gpuOp.Surface);
        Assert.Same(fallback, ready.Surface.AcquireLatestFrame()!.SoftwareFallback);
    }

    // ------------------------------------------------------------ 2. OnViewportResize（尺寸 + DPI Scale + 去重）

    [Fact]
    public void OnViewportResize_tracks_layout_size_and_dpi_scale_without_duplicates()
    {
        var width = new State<float>(100);
        var height = new State<float>(60);
        var readySizes = new List<PixelSize>();
        var resizes = new List<PixelSize>();

        var h = new PipelineHarness(
            new Lambda
            {
                Render = () => new GpuViewport
                {
                    Id = "vp",
                    Style = $"width: {width.Value}px; height: {height.Value}px; padding: 10px; box-sizing: border-box;",
                    OnInteropReady = e => readySizes.Add(e.PixelSize),
                    OnViewportResize = s => resizes.Add(s),
                },
            },
            width: 400,
            height: 300,
            scale: 1.0f);

        // 初始内容盒为 (100 - 20) × (60 - 20) = 80 × 40 @ 1.0x
        Assert.Equal([new PixelSize(80, 40)], readySizes);
        Assert.Empty(resizes);

        // 相同尺寸再次运行帧不重复回调
        h.Root.RunFrame();
        Assert.Empty(resizes);

        // 布局尺寸变化：(201 - 20) × (101 - 20) = 181 × 81 @ 1.0x
        width.Value = 201;
        height.Value = 101;
        h.Frame();
        Assert.Equal([new PixelSize(181, 81)], resizes);

        // 相同尺寸再次运行帧不重复触发
        h.Root.RunFrame();
        Assert.Single(resizes);

        // DPI Scale 变化至 1.5x：Round(181 * 1.5) = 272, Round(81 * 1.5) = 122
        h.Pipeline.SetViewport(new Size(400, 300), 1.5f);
        h.Root.RunFrame();
        Assert.Equal([new PixelSize(181, 81), new PixelSize(272, 122)], resizes);

        // 相同 Scale 再次运行帧不重复触发
        h.Root.RunFrame();
        Assert.Equal(2, resizes.Count);
    }

    // ------------------------------------------------------------ 3. Present + Mailbox + 跨线程安全

    [Fact]
    public void Present_emits_DrawGpuSurface_and_replaces_frame_with_mailbox_onConsumed()
    {
        var interop = new HeadlessGpuInteropFeature();
        using var tex1 = interop.ImportTexture(ValidDesc(320, 180, handle: 0x101));
        using var tex2 = interop.ImportTexture(ValidDesc(320, 180, handle: 0x102));

        GpuSurface? surface = null;
        var h = new PipelineHarness(
            new GpuViewport
            {
                Id = "vp",
                Width = 320,
                Height = 180,
                Sampling = ImageSampling.Nearest,
                OnInteropReady = e => surface = e.Surface,
            },
            deferMount: true);
        h.Root.GpuInterop = interop;
        h.MountNow();

        Assert.NotNull(surface);
        // 未提交帧前不产生 DrawGpuSurface
        Assert.DoesNotContain(CollectOps(h.Pipeline.Frame), o => o.Op == DrawOp.DrawGpuSurface);

        int consumed1 = 0, consumed2 = 0;
        var sync1 = new ExternalGpuFrameSync
        {
            Kind = ExternalGpuSyncKind.MetalSharedEvent,
            SyncHandle = 0x5001,
            AcquireKey = 1,
            ReleaseKey = 2,
            TimeoutMs = 16,
        };
        surface!.Present(tex1, in sync1, () => consumed1++);
        Assert.Equal(0, consumed1);
        Assert.True(h.FrameRequests > 0);

        h.Frame();
        var gpuOp = Assert.Single(CollectOps(h.Pipeline.Frame), o => o.Op == DrawOp.DrawGpuSurface);
        Assert.Same(surface, gpuOp.Surface);
        Assert.Equal(new Rect(0, 0, 320, 180), gpuOp.GpuCmd!.Value.Dst);
        Assert.Equal(ImageSampling.Nearest, gpuOp.GpuCmd!.Value.Sampling);
        Assert.Equal(1f, gpuOp.GpuCmd!.Value.Opacity);

        // Mailbox 语义：提交新帧覆盖未消费旧帧时立即触发一次 onConsumed
        var sync2 = new ExternalGpuFrameSync { Kind = ExternalGpuSyncKind.ImplicitSameQueue };
        surface.Present(tex2, in sync2, () => consumed2++);
        Assert.Equal(1, consumed1);
        Assert.Equal(0, consumed2);
        var latest = surface.AcquireLatestFrame();
        Assert.NotNull(latest);
        Assert.Same(tex2, latest!.Texture);
        Assert.Equal(ExternalGpuSyncKind.ImplicitSameQueue, latest.Sync.Kind);

        // Clear 清空当前帧并通知旧帧回收，重绘后不再发射 DrawGpuSurface
        surface.Clear();
        Assert.Equal(1, consumed2);
        h.Frame();
        Assert.DoesNotContain(CollectOps(h.Pipeline.Frame), o => o.Op == DrawOp.DrawGpuSurface);
    }

    [Fact]
    public void Cross_thread_Present_marshals_dirty_invalidation_through_Dispatcher()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(300, 200) });
        var interop = new HeadlessGpuInteropFeature();
        using var backend = new GpuInteropRenderBackend(interop);
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);

        GpuSurface? surface = null;
        host.Mount(new GpuViewport
        {
            Id = "vp",
            Width = 200,
            Height = 100,
            OnInteropReady = e => surface = e.Surface,
        });

        int completedFrames = 0;
        host.FrameCompleted += _ => completedFrames++;

        // 跑完首次呈现帧，进入静止态
        platform.RunFrame();
        Assert.Equal(1, completedFrames);
        platform.RunFrame();
        Assert.Equal(1, completedFrames); // 静止态下不再触发新帧
        Assert.DoesNotContain(CollectOps(host.PresentedFrame), o => o.Op == DrawOp.DrawGpuSurface);

        using var tex1 = interop.ImportTexture(ValidDesc(200, 100, handle: 0x201));
        using var tex2 = interop.ImportTexture(ValidDesc(200, 100, handle: 0x202));
        int consumed1 = 0, consumed2 = 0;

        // 从外部 3D 渲染线程连续提交两帧（保持测试主线程为 UI 线程）
        Exception? workerError = null;
        var worker = new Thread(() =>
        {
            try
            {
                Assert.False(platform.Dispatcher.CheckAccess());
                surface!.Present(tex1, default, () => Interlocked.Increment(ref consumed1));
                surface.Present(tex2, default, () => Interlocked.Increment(ref consumed2));
            }
            catch (Exception ex) { workerError = ex; }
        }) { IsBackground = true };
        worker.Start();
        worker.Join();
        Assert.Null(workerError);

        Assert.Equal(1, Volatile.Read(ref consumed1));
        Assert.Equal(0, Volatile.Read(ref consumed2));

        // 推进宿主帧：Dispatcher 排空投递任务 -> UI 线程标脏 -> 渲染新帧
        platform.RunFrame();
        Assert.Equal(2, completedFrames);

        var gpuOp = Assert.Single(CollectOps(host.PresentedFrame), o => o.Op == DrawOp.DrawGpuSurface);
        Assert.Same(surface, gpuOp.Surface);
        Assert.Same(tex2, surface!.AcquireLatestFrame()!.Texture);
        // 静止模式下本帧渲染完毕后不再继续请求帧
        platform.RunFrame();
        Assert.Equal(2, completedFrames);
    }

    // ------------------------------------------------------------ 4. ContinuousRendering 与 RequestRender

    [Fact]
    public void ContinuousRendering_drives_OnRenderTick_and_stops_requesting_frames_when_disabled()
    {
        var platform = new HeadlessPlatform { FrameInterval = TimeSpan.FromMilliseconds(16), DefaultScale = 1.5 };
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(400, 300) });
        var interop = new HeadlessGpuInteropFeature();
        using var backend = new GpuInteropRenderBackend(interop);
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);

        var continuous = new State<bool>(true);
        var ticks = new List<GpuViewportFrameEventArgs>();
        GpuViewportElement? element = null;
        using var tex = interop.ImportTexture(ValidDesc(150, 75, handle: 0x301));

        host.Mount(new Lambda
        {
            Render = () => new GpuViewport
            {
                Id = "vp",
                Width = 100,
                Height = 50,
                ContinuousRendering = continuous.Value,
                OnInteropReady = e => element = e.Element,
                OnRenderTick = args =>
                {
                    ticks.Add(args);
                    args.Surface.Present(tex);
                },
            },
        });

        int completedFrames = 0;
        host.FrameCompleted += _ => completedFrames++;

        platform.RunFrame();
        Assert.Single(ticks);
        Assert.Equal(1, completedFrames);

        platform.RunFrame();
        Assert.Equal(2, ticks.Count);
        Assert.Equal(2, completedFrames);
        Assert.True(ticks[1].Timestamp > ticks[0].Timestamp);
        Assert.Equal(new PixelSize(150, 75), ticks[1].PixelSize);
        Assert.Equal(1.5, ticks[1].Scale);

        // 关闭连续渲染：再跑一帧应用状态变更后应彻底静止（0 帧请求开销）
        continuous.Value = false;
        platform.RunFrame();
        int countAfterDisable = ticks.Count;
        int framesAfterDisable = completedFrames;
        long frameBeforeIdle = host.Root.FrameNumber;

        platform.RunFrame();
        platform.RunFrame();
        Assert.Equal(countAfterDisable, ticks.Count);
        Assert.Equal(framesAfterDisable, completedFrames);
        Assert.Equal(frameBeforeIdle, host.Root.FrameNumber);

        // 静止模式下手动调用 RequestRender()：只推进一帧并重新静止
        Assert.NotNull(element);
        element!.RequestRender();

        platform.RunFrame();
        Assert.Equal(countAfterDisable + 1, ticks.Count);
        Assert.Equal(framesAfterDisable + 1, completedFrames);

        // 下一帧不再继续执行（0 帧请求）
        platform.RunFrame();
        Assert.Equal(countAfterDisable + 1, ticks.Count);
        Assert.Equal(framesAfterDisable + 1, completedFrames);
    }

    // ------------------------------------------------------------ 5. SimulateContextLost 与 HeadlessGpuInteropFeature 校验

    [Fact]
    public void SimulateContextLost_invalidates_textures_and_forwards_OnContextLost_to_UI_thread()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(300, 200) });
        var interop = new HeadlessGpuInteropFeature();
        using var backend = new GpuInteropRenderBackend(interop);
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);

        int contextLostCalls = 0;
        bool calledOnUiThread = false;
        host.Mount(new GpuViewport
        {
            Id = "vp",
            Width = 100,
            Height = 100,
            OnContextLost = () =>
            {
                contextLostCalls++;
                calledOnUiThread = platform.Dispatcher.CheckAccess();
            },
        });
        platform.RunFrame();

        using var tex = interop.ImportTexture(ValidDesc(100, 100, handle: 0x401));
        Assert.True(interop.IsAvailable);
        Assert.True(tex.IsValid);
        Assert.Single(interop.ActiveTextures);

        // 从后台线程模拟设备丢失：应立即失效纹理并通过 Dispatcher 转发到 UI 线程
        Exception? workerError = null;
        var worker = new Thread(() =>
        {
            try
            {
                Assert.False(platform.Dispatcher.CheckAccess());
                interop.SimulateContextLost();
            }
            catch (Exception ex) { workerError = ex; }
        }) { IsBackground = true };
        worker.Start();
        worker.Join();
        Assert.Null(workerError);

        Assert.False(interop.IsAvailable);
        Assert.False(tex.IsValid);
        Assert.Empty(interop.ActiveTextures);
        Assert.Equal(1, interop.ContextLostCount);
        Assert.Equal(0, contextLostCalls);

        platform.RunFrame();
        Assert.Equal(1, contextLostCalls);
        Assert.True(calledOnUiThread);

        // 设备丢失后导入纹理必须抛出 GpuInteropException
        Assert.Throws<GpuInteropException>(() => interop.ImportTexture(ValidDesc(64, 64, handle: 0x402)));

        // 模拟设备恢复后可再次导入新纹理，但旧纹理保持失效
        interop.SimulateContextRestored();
        using var texAfterRestore = interop.ImportTexture(ValidDesc(64, 64, handle: 0x403));
        Assert.True(texAfterRestore.IsValid);
        Assert.False(tex.IsValid);
    }

    [Fact]
    public void SimulateResourcesInvalidated_keeps_interop_available_and_forwards_OnResourcesInvalidated_with_a_render_tick()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(300, 200) });
        var interop = new HeadlessGpuInteropFeature();
        using var backend = new GpuInteropRenderBackend(interop);
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);

        int invalidatedCalls = 0, contextLostCalls = 0, ticks = 0;
        bool calledOnUiThread = false;
        host.Mount(new GpuViewport
        {
            Id = "vp",
            Width = 100,
            Height = 100,
            OnContextLost = () => contextLostCalls++,
            OnResourcesInvalidated = () =>
            {
                invalidatedCalls++;
                calledOnUiThread = platform.Dispatcher.CheckAccess();
            },
            OnRenderTick = _ => ticks++,
        });
        platform.RunFrame();
        int ticksBefore = ticks;

        using var tex = interop.ImportTexture(ValidDesc(100, 100, handle: 0x501));
        Assert.True(tex.IsValid);

        var worker = new Thread(interop.SimulateResourcesInvalidated) { IsBackground = true };
        worker.Start();
        worker.Join();

        Assert.True(interop.IsAvailable);
        Assert.False(tex.IsValid);
        Assert.Equal(0, invalidatedCalls);

        platform.RunFrame();
        Assert.Equal(1, invalidatedCalls);
        Assert.True(calledOnUiThread);
        Assert.Equal(0, contextLostCalls);
        // 非连续渲染模式下也补一次渲染节拍，便于在 OnRenderTick 中重新导入
        Assert.True(ticks > ticksBefore);

        using var reimported = interop.ImportTexture(ValidDesc(100, 100, handle: 0x502));
        Assert.True(reimported.IsValid);
    }

    [Fact]
    public void HeadlessGpuInteropFeature_validates_invalid_descriptors_with_GpuInteropException()
    {
        var interop = new HeadlessGpuInteropFeature(
            supportedHandleKinds: [ExternalGpuHandleKind.IOSurface, ExternalGpuHandleKind.DmaBufFd]);

        // HandleKind == None
        Assert.Throws<GpuInteropException>(() => interop.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.None,
            Handle = 0x100,
            Width = 64,
            Height = 64,
        }));

        // 不支持的 HandleKind
        Assert.Throws<GpuInteropException>(() => interop.ImportTexture(ValidDesc(64, 64, handle: 0x100, kind: ExternalGpuHandleKind.DxgiNtHandle)));

        // 零句柄
        Assert.Throws<GpuInteropException>(() => interop.ImportTexture(ValidDesc(64, 64, handle: 0)));

        // 负 FD
        Assert.Throws<GpuInteropException>(() => interop.ImportTexture(ValidDesc(64, 64, handle: -1, kind: ExternalGpuHandleKind.DmaBufFd)));

        // 非法宽高
        Assert.Throws<GpuInteropException>(() => interop.ImportTexture(ValidDesc(0, 64, handle: 0x100)));
        Assert.Throws<GpuInteropException>(() => interop.ImportTexture(ValidDesc(64, -10, handle: 0x100)));
        Assert.Throws<GpuInteropException>(() => interop.ImportTexture(ValidDesc(interop.MaxTextureDimension + 1, 64, handle: 0x100)));

        // 负偏移/步长
        Assert.Throws<GpuInteropException>(() => interop.ImportTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = 5,
            Width = 64,
            Height = 64,
            RowPitch = -4,
        }));
    }

    // ------------------------------------------------------------ 6. 卸载清理、事件退订与无内存泄漏

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsAlive(WeakReference<GpuViewportElement> weak) => weak.TryGetTarget(out _);

    [Fact]
    public void Unmount_disposes_owned_surface_unsubscribes_events_and_prevents_leaks()
    {
        var interop = new HeadlessGpuInteropFeature();
        var show = new State<bool>(true);
        int contextLostCalls = 0;
        int consumedOnDispose = 0;

        var (h, weakElement, ownedSurface) = MountAndCaptureOwned(interop, show, () => contextLostCalls++, () => consumedOnDispose++);

        Assert.False(ownedSurface.IsDisposed);
        Assert.Equal(0, consumedOnDispose);

        // 卸载组件
        show.Value = false;
        h.Frame();

        // 内部 GpuSurface 已被释放，未消费帧已收到回收通知，且元素已注销
        Assert.True(ownedSurface.IsDisposed);
        Assert.Equal(1, consumedOnDispose);
        Assert.True(h.Root.GpuViewportsOrNull is null or { Count: 0 });

        // 卸载后再触发 ContextLost 不再回调
        interop.SimulateContextLost();
        Assert.Equal(0, contextLostCalls);

        // 验证无强引用残留（GC 可回收已卸载的 GpuViewportElement）
        for (int i = 0; i < 4 && IsAlive(weakElement); i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
        }
        Assert.False(IsAlive(weakElement));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (PipelineHarness Harness, WeakReference<GpuViewportElement> WeakElement, GpuSurface OwnedSurface)
        MountAndCaptureOwned(HeadlessGpuInteropFeature interop, State<bool> show, Action onContextLost, Action onConsumed)
    {
        WeakReference<GpuViewportElement>? weak = null;
        GpuSurface? capturedSurface = null;
        using var tex = interop.ImportTexture(ValidDesc(64, 64, handle: 0x601));

        var h = new PipelineHarness(
            new Lambda
            {
                Render = () => show.Value
                    ? new GpuViewport
                    {
                        Width = 64,
                        Height = 64,
                        OnInteropReady = e =>
                        {
                            weak = new WeakReference<GpuViewportElement>(e.Element);
                            capturedSurface = e.Surface;
                            e.Surface.Present(tex, default, onConsumed);
                        },
                        OnContextLost = onContextLost,
                    }
                    : new Div(),
            },
            deferMount: true);
        h.Root.GpuInterop = interop;
        h.MountNow();
        return (h, weak!, capturedSurface!);
    }

    [Fact]
    public void Unmount_preserves_external_surface_and_unsubscribes_FramePresented()
    {
        var interop = new HeadlessGpuInteropFeature();
        using var externalSurface = new GpuSurface();
        using var tex = interop.ImportTexture(ValidDesc(64, 64, handle: 0x602));
        var show = new State<bool>(true);

        var (h, weakElement) = MountAndCaptureExternal(interop, externalSurface, show);
        Assert.False(externalSurface.IsDisposed);

        show.Value = false;
        h.Frame();

        // 外部传入的 GpuSurface 不由组件释放
        Assert.False(externalSurface.IsDisposed);

        // 卸载后外部线程继续 Present 不再向已卸载元素请求帧
        int requestsBefore = h.FrameRequests;
        externalSurface.Present(tex);
        Assert.Equal(requestsBefore, h.FrameRequests);

        // 外部 GpuSurface 不再持有已卸载的 GpuViewportElement
        for (int i = 0; i < 4 && IsAlive(weakElement); i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
        }
        Assert.False(IsAlive(weakElement));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (PipelineHarness Harness, WeakReference<GpuViewportElement> WeakElement)
        MountAndCaptureExternal(HeadlessGpuInteropFeature interop, GpuSurface externalSurface, State<bool> show)
    {
        WeakReference<GpuViewportElement>? weak = null;
        var h = new PipelineHarness(
            new Lambda
            {
                Render = () => show.Value
                    ? new GpuViewport
                    {
                        Surface = externalSurface,
                        Width = 64,
                        Height = 64,
                        OnInteropReady = e => weak = new WeakReference<GpuViewportElement>(e.Element),
                    }
                    : new Div(),
            },
            deferMount: true);
        h.Root.GpuInterop = interop;
        h.MountNow();
        return (h, weak!);
    }

    // ------------------------------------------------------------ 7. CSS object-fit / border-radius / 弹窗叠层（无 Airspace）

    [Fact]
    public void ObjectFit_contain_and_cover_and_object_position_compute_destination_and_clip()
    {
        var interop = new HeadlessGpuInteropFeature();
        using var surface = new GpuSurface();
        using var tex = interop.ImportTexture(ValidDesc(400, 200, handle: 0x701));
        surface.Present(tex);

        // contain: 400×200 (2:1) 放进 200×200 -> (0, 50, 200, 100)
        var containHarness = new PipelineHarness(new GpuViewport
        {
            Surface = surface,
            Style = "width: 200px; height: 200px; object-fit: contain;",
        });
        var containOps = CollectOps(containHarness.Pipeline.Frame);
        var containGpu = Assert.Single(containOps, o => o.Op == DrawOp.DrawGpuSurface);
        Assert.Equal(new Rect(0, 50, 200, 100), containGpu.GpuCmd!.Value.Dst);

        // contain + object-position: left top -> (0, 0, 200, 100)
        var topLeftHarness = new PipelineHarness(new GpuViewport
        {
            Surface = surface,
            Style = "width: 200px; height: 200px; object-fit: contain; object-position: left top;",
        });
        var topLeftGpu = Assert.Single(CollectOps(topLeftHarness.Pipeline.Frame), o => o.Op == DrawOp.DrawGpuSurface);
        Assert.Equal(new Rect(0, 0, 200, 100), topLeftGpu.GpuCmd!.Value.Dst);

        // cover: 400×200 放进 200×200 -> (-100, 0, 400, 200) 且裁剪到内容盒 (0, 0, 200, 200)
        var coverHarness = new PipelineHarness(new GpuViewport
        {
            Surface = surface,
            Style = "width: 200px; height: 200px; object-fit: cover;",
        });
        var coverOps = CollectOps(coverHarness.Pipeline.Frame);
        int clipIdx = coverOps.FindIndex(o => o.Op == DrawOp.ClipRect && o.ClipRect == new Rect(0, 0, 200, 200));
        int drawIdx = coverOps.FindIndex(o => o.Op == DrawOp.DrawGpuSurface);
        Assert.True(clipIdx >= 0 && drawIdx > clipIdx, "object-fit: cover should clip to contentBox before DrawGpuSurface");
        Assert.Equal(new Rect(-100, 0, 400, 200), coverOps[drawIdx].GpuCmd!.Value.Dst);
    }

    [Fact]
    public void BorderRadius_and_overlay_popup_compose_cleanly_without_airspace_occlusion()
    {
        var interop = new HeadlessGpuInteropFeature();
        using var surface = new GpuSurface();
        using var tex = interop.ImportTexture(ValidDesc(200, 120, handle: 0x801));
        surface.Present(tex);

        var popupColor = Color.FromRgb(255, 0, 0);
        var h = new PipelineHarness(new Div
        {
            Style = "position: relative; width: 300px; height: 200px;",
            Children =
            {
                new GpuViewport
                {
                    Id = "vp",
                    Surface = surface,
                    Style = "width: 200px; height: 120px; border-radius: 16px;",
                },
                new Portal
                {
                    Children =
                    {
                        new Div
                        {
                            Id = "popup",
                            Style = "position: fixed; left: 20px; top: 20px; width: 100px; height: 60px; background-color: rgb(255, 0, 0);",
                        },
                    },
                },
            },
        });

        var ops = CollectOps(h.Pipeline.Frame);

        // border-radius 通过 ClipRoundRect 裁剪 DrawGpuSurface
        int roundClipIdx = ops.FindIndex(o => o.Op == DrawOp.ClipRoundRect
            && o.ClipRoundRect is { } rr && Math.Abs(rr.TopLeft.Width - 16f) < 0.01f);
        int gpuDrawIdx = ops.FindIndex(o => o.Op == DrawOp.DrawGpuSurface);
        Assert.True(roundClipIdx >= 0 && gpuDrawIdx > roundClipIdx,
            "GpuViewport with border-radius must clip via ClipRoundRect before DrawGpuSurface");

        // Portal 弹窗背景绘制在 DrawGpuSurface 之后（标准 DisplayList 合成，无 Airspace 遮挡）
        int popupFillIdx = ops.FindLastIndex(o => o.Op == DrawOp.FillRect
            && o.FillColor is { } c && Math.Abs(c.R - popupColor.R) < 0.01f && c.G < 0.01f && c.B < 0.01f);
        Assert.True(popupFillIdx > gpuDrawIdx,
            "Overlay popup must paint after DrawGpuSurface with no airspace occlusion");

        // 命中测试同样优先命中上层弹窗而非底层 GpuViewport
        var hitPopup = h.Pipeline.HitTest(new Point(50, 40));
        Assert.Equal("popup", hitPopup?.Id);
        var hitViewport = h.Pipeline.HitTest(new Point(150, 100));
        Assert.Equal("vp", hitViewport?.Id);
    }
}
