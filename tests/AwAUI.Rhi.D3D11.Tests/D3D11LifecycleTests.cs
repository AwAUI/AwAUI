using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.D3D11.Interop;

namespace AwAUI.Rhi.D3D11.Tests;

/// <summary>
/// 不依赖 Windows d3d11.dll 的 D3D11 生命周期与 COM 调用顺序测试（在 macOS/Linux/Windows 上均可运行）。
/// 通过内存伪造 COM vtable 驱动真实的 <see cref="D3D11Device"/>、<see cref="D3D11Swapchain"/>、
/// <see cref="D3D11CommandList"/> 与 <see cref="GpuRenderBackend"/>，验证 #43 涉及的
/// ResizeBuffers 前解绑/释放/Flush 契约、事件查询与 Present 顺序、异常/弃置路径与重入 Resize 防护。
/// </summary>
public sealed class D3D11LifecycleTests
{
    [Fact]
    public void Swapchain_resize_waits_idle_unbinds_releases_backbuffer_flushes_then_resizes_buffers()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        var surface = new FakeWin32Surface(new PixelSize(400, 300));
        using var swapchain = (D3D11Swapchain)device.CreateSwapchain(surface);

        // 1. 渲染一帧（包含上传与清屏绘制），验证事件查询 End 在 Present 之前，且 Present 之前已入队追踪。
        var backBuffer = swapchain.AcquireNextTexture()!;
        Assert.NotNull(backBuffer);

        harness.ClearEvents();
        using (var cl = device.BeginCommands())
        {
            cl.Upload(new byte[64]);
            var pass = cl.BeginRenderPass(new GpuRenderPassDesc(backBuffer, GpuLoadAction.Clear, Color.White));
            pass.SetPipeline(GpuPipelineKind.Quad, GpuBlendState.Replace);
            pass.DrawInstanced(4, 1, 0);
            pass.End();
            cl.Present(swapchain);
            cl.Submit();
        }

        int eventEndIdx = harness.FindEventIndex("Context.End:Event");
        int presentIdx = harness.FindEventIndex("SwapChain.Present");
        Assert.True(eventEndIdx >= 0, "Expected event query End to be emitted.");
        Assert.True(presentIdx > eventEndIdx, "Event query End must be emitted before SwapChain.Present.");
        Assert.Equal(1, device.InFlightCount);

        // 2. 触发 Resize：必须按 WaitIdle(GetData) -> OMSetRenderTargets(0,null,null) -> ClearState
        //    -> Release(RTV/BackBuffer) -> Flush -> ResizeBuffers 严格顺序执行。
        harness.ClearEvents();
        swapchain.Resize(new PixelSize(800, 600));

        Assert.Equal(0, device.InFlightCount);
        Assert.Equal(new PixelSize(800, 600), swapchain.Size);
        Assert.True(backBuffer.IsDisposed);

        int getDataIdx = harness.FindEventIndex("Context.GetData:Event");
        int omUnbindIdx = harness.FindEventIndex("Context.OMSetRenderTargets:Unbind");
        int clearStateIdx = harness.FindEventIndex("Context.ClearState");
        int releaseRtvIdx = harness.FindEventIndex("Release:BackBufferRtv");
        int releaseTexIdx = harness.FindEventIndex("Release:BackBuffer");
        int flushIdx = harness.FindEventIndex("Context.Flush");
        int resizeIdx = harness.FindEventIndex("SwapChain.ResizeBuffers:800x600");

        Assert.True(getDataIdx >= 0, "Expected WaitIdle to poll in-flight event query before ResizeBuffers.");
        Assert.True(omUnbindIdx > getDataIdx, "Expected OMSetRenderTargets(0, null, null) after WaitIdle.");
        Assert.True(clearStateIdx > omUnbindIdx, "Expected ClearState after OMSetRenderTargets unbind.");
        Assert.True(releaseRtvIdx > clearStateIdx, "Expected back-buffer RTV release after ClearState.");
        Assert.True(releaseTexIdx > clearStateIdx, "Expected back-buffer texture release after ClearState.");
        Assert.True(flushIdx > releaseRtvIdx && flushIdx > releaseTexIdx, "Expected ID3D11DeviceContext::Flush after releasing back-buffer COM refs.");
        Assert.True(resizeIdx > flushIdx, "Expected IDXGISwapChain::ResizeBuffers only after Flush.");
        Assert.Equal(0, harness.LiveBackBufferCount);
        Assert.Equal(0, harness.LiveBackBufferRtvCount);
    }

    // 首次画模糊时才创建滤镜着色器，会让随后的 Present 等驱动编译约 30 ms：首帧之后就在后台建好，且只建一次。
    [Fact]
    public void First_present_prepares_the_filter_shader_once_in_the_background()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        var background = new List<Action>();
        device.RunInBackground = background.Add;
        using var swapchain = (D3D11Swapchain)device.CreateSwapchain(new FakeWin32Surface(new PixelSize(400, 300)));

        Assert.Empty(background);
        PresentOnce(device, swapchain);
        PresentOnce(device, swapchain);

        Assert.Single(background);
        Assert.False(device.HasFilterShader);
        background[0]();
        Assert.True(device.HasFilterShader);
    }

    [Fact]
    public void Presentation_reset_generation_recreates_swapchain_on_next_visible_acquire()
    {
        // #296：运行期切换 ExcludeFromCapture 递增 PresentationResetGeneration 时，
        // 初始代次不重复重建；运行期递增后在下次可见 AcquireNextTexture 重建交换链；空尺寸期间延迟到恢复非空尺寸后重建。
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        var surface = new FakeWin32Surface(new PixelSize(400, 300)) { ResetGeneration = 1 };
        using var swapchain = (D3D11Swapchain)device.CreateSwapchain(surface);
        IntPtr initialHandle = swapchain.Handle;

        // 1. 构造时已同步初始代次：首次 Acquire 不触发重建
        Assert.NotNull(swapchain.AcquireNextTexture());
        Assert.Equal(initialHandle, swapchain.Handle);

        // 2. 运行期递增代次：下一次 Acquire 释放旧交换链并创建新交换链
        surface.ResetGeneration = 2;
        Assert.NotNull(swapchain.AcquireNextTexture());
        IntPtr rebuiltHandle = swapchain.Handle;
        Assert.NotEqual(IntPtr.Zero, rebuiltHandle);
        Assert.NotEqual(initialHandle, rebuiltHandle);

        // 3. 最小化（空尺寸）期间递增代次：Acquire 返回 null，恢复非空尺寸后才重建
        swapchain.Resize(default);
        surface.ResetGeneration = 3;
        Assert.Null(swapchain.AcquireNextTexture());

        swapchain.Resize(new PixelSize(400, 300));
        Assert.NotNull(swapchain.AcquireNextTexture());
        Assert.NotEqual(rebuiltHandle, swapchain.Handle);
    }

    [Fact]
    public void Multiple_swapchains_scale_in_flight_budget_and_restore_on_dispose()
    {
        // #291：主窗口 + DevTools 窗口共享同一 D3D11Device 时按活跃交换链数扩展在途帧预算，关闭后回落
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        Assert.Equal(D3D11Device.MaxFramesInFlight, device.EffectiveMaxFramesInFlight);

        using var s1 = (D3D11Swapchain)device.CreateSwapchain(new FakeWin32Surface(new PixelSize(400, 300)));
        Assert.Equal(D3D11Device.MaxFramesInFlight, device.EffectiveMaxFramesInFlight);

        using (var s2 = (D3D11Swapchain)device.CreateSwapchain(new FakeWin32Surface(new PixelSize(400, 300))))
        {
            Assert.Equal(D3D11Device.MaxFramesInFlight * 2, device.EffectiveMaxFramesInFlight);
        }

        Assert.Equal(D3D11Device.MaxFramesInFlight, device.EffectiveMaxFramesInFlight);
    }

    [Fact]
    public void External_interop_enables_multithread_protection_once_and_uses_explicit_srv_desc_for_typeless_shared_textures()
    {
        // #290：外部 3D 渲染器请求 D3D11 互操作信息或导入 _TYPELESS 共享纹理时，
        // 应按需启用 ID3D10Multithread 保护，并先传显式 Texture2D SRV 描述以免 _TYPELESS 纹理 E_INVALIDARG 失败。
        using var harness = new FakeD3D11ComHarness { RejectNullSrvDesc = true };
        using var device = harness.CreateDevice();

        harness.ClearEvents();
        var interop1 = device.GetInteropInfo();
        var interop2 = device.GetInteropInfo();
        Assert.NotNull(interop1);
        Assert.NotNull(interop2);
        Assert.Single(harness.Events, static e => e == "Multithread.SetProtected:True");
        Assert.Contains("Release:Multithread", harness.Events);

        using var imported = device.ImportExternalTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DxgiGlobalHandle,
            Handle = new nint(0x4321),
            Width = 640,
            Height = 360,
            Format = ExternalGpuPixelFormat.Bgra8Unorm,
        });

        Assert.NotNull(imported);
        Assert.True(harness.LastSrvDesc.HasValue);
        Assert.Equal(D3D11Constants.DxgiFormatB8G8R8A8Unorm, harness.LastSrvDesc.Value.Format);
        Assert.Equal(D3D11Constants.SrvDimensionTexture2D, harness.LastSrvDesc.Value.ViewDimension);
        Assert.Equal(0u, harness.LastSrvDesc.Value.MostDetailedMip);
        Assert.Equal(uint.MaxValue, harness.LastSrvDesc.Value.MipLevels);
        // GetInteropInfo 已启用过一次多线程保护，ImportExternalTexture 不应重复调用 SetMultithreadProtected
        Assert.Single(harness.Events, static e => e == "Multithread.SetProtected:True");
    }

    [Fact]
    public void Import_external_texture_falls_back_to_null_srv_desc_when_explicit_desc_is_rejected()
    {
        using var harness = new FakeD3D11ComHarness { RejectExplicitSrvDesc = true };
        using var device = harness.CreateDevice();

        using var imported = device.ImportExternalTexture(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DxgiGlobalHandle,
            Handle = new nint(0x5678),
            Width = 320,
            Height = 240,
            Format = ExternalGpuPixelFormat.Rgba8Unorm,
        });

        Assert.NotNull(imported);
        Assert.Equal(2, harness.CreateSrvCallCount);
        Assert.Null(harness.LastSrvDesc);
        Assert.Single(harness.Events, static e => e == "Multithread.SetProtected:True");
    }

    [Fact]
    public void Background_filter_shader_work_does_not_touch_a_disposed_device()
    {
        using var harness = new FakeD3D11ComHarness();
        var device = harness.CreateDevice();
        var background = new List<Action>();
        device.RunInBackground = background.Add;
        using (var swapchain = (D3D11Swapchain)device.CreateSwapchain(new FakeWin32Surface(new PixelSize(400, 300))))
            PresentOnce(device, swapchain);
        device.Dispose();

        int events = harness.Events.Count;
        Assert.Single(background)();

        Assert.False(device.HasFilterShader);
        Assert.Equal(events, harness.Events.Count);
    }

    static void PresentOnce(D3D11Device device, D3D11Swapchain swapchain)
    {
        var target = swapchain.AcquireNextTexture()!;
        using var cl = device.BeginCommands();
        cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, Color.White)).End();
        cl.Present(swapchain);
        cl.Submit();
    }

    [Fact]
    public void Swapchain_dispose_unbinds_releases_backbuffer_and_flushes_before_releasing_swapchain()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        var surface = new FakeWin32Surface(new PixelSize(320, 240));
        var swapchain = (D3D11Swapchain)device.CreateSwapchain(surface);

        var backBuffer = swapchain.AcquireNextTexture()!;
        using (var cl = device.BeginCommands())
        {
            cl.BeginRenderPass(new GpuRenderPassDesc(backBuffer, GpuLoadAction.Clear, Color.Black)).End();
            cl.Present(swapchain);
            cl.Submit();
        }

        harness.ClearEvents();
        swapchain.Dispose();

        int omUnbindIdx = harness.FindEventIndex("Context.OMSetRenderTargets:Unbind");
        int clearStateIdx = harness.FindEventIndex("Context.ClearState");
        int releaseRtvIdx = harness.FindEventIndex("Release:BackBufferRtv");
        int releaseTexIdx = harness.FindEventIndex("Release:BackBuffer");
        int flushIdx = harness.FindEventIndex("Context.Flush");
        int releaseSwapChainIdx = harness.FindEventIndex("Release:SwapChain");

        Assert.True(omUnbindIdx >= 0);
        Assert.True(clearStateIdx > omUnbindIdx);
        Assert.True(releaseRtvIdx > clearStateIdx && releaseTexIdx > clearStateIdx);
        Assert.True(flushIdx > releaseRtvIdx && flushIdx > releaseTexIdx);
        Assert.True(releaseSwapChainIdx > flushIdx);
        Assert.Equal(0, harness.LiveBackBufferCount);
        Assert.Equal(0, harness.LiveBackBufferRtvCount);
    }

    [Fact]
    public void Submit_tracks_in_flight_work_before_present_and_preserves_resources_when_present_fails()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        var surface = new FakeWin32Surface(new PixelSize(400, 300));
        using var swapchain = (D3D11Swapchain)device.CreateSwapchain(surface);

        var backBuffer = swapchain.AcquireNextTexture()!;
        harness.PresentResult = D3D11Constants.DxgiErrorDeviceRemoved;
        harness.ClearEvents();

        GpuCommandList commands = device.BeginCommands();
        commands.Upload(new byte[128]);
        commands.BeginRenderPass(new GpuRenderPassDesc(backBuffer, GpuLoadAction.Clear, Color.White)).End();
        commands.Present(swapchain);

        Assert.Throws<GpuException>(() => commands.Submit());

        // Present 失败前事件查询已插入且提交已入队，后续 Dispose() 不得提前释放或重复归还资源。
        int eventEndIdx = harness.FindEventIndex("Context.End:Event");
        int presentIdx = harness.FindEventIndex("SwapChain.Present");
        int flushIdx = harness.FindEventIndex("Context.Flush");
        Assert.True(eventEndIdx >= 0 && presentIdx > eventEndIdx);
        Assert.True(flushIdx > presentIdx, "Failed Present must unbind, release back-buffer, and Flush.");
        Assert.Equal(1, device.InFlightCount);
        Assert.True(device.IsLost);
        Assert.True(backBuffer.IsDisposed);

        // 调用方 catch 块通常会调用 commands.Dispose()，提交后应为幂等空操作。
        int eventsBeforeDispose = harness.Events.Count;
        commands.Dispose();
        Assert.Equal(eventsBeforeDispose, harness.Events.Count);
        Assert.Equal(1, device.InFlightCount);
    }

    [Fact]
    public void Abandoned_command_list_closes_disjoint_query_and_tracks_in_flight_chunks()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        using var target = device.CreateTexture(new GpuTextureDesc(64, 64, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

        harness.ClearEvents();
        using (var cl = device.BeginCommands())
        {
            cl.Upload(new byte[256]);
            _ = cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, Color.Transparent));
            // 模拟中途抛异常未调用 pass.End() / cl.Submit()，由 using 触发 Dispose()。
        }

        Assert.True(harness.FindEventIndex("Context.OMSetRenderTargets:Unbind") >= 0);
        Assert.True(harness.FindEventIndex("Context.End:TimestampEnd") >= 0);
        Assert.True(harness.FindEventIndex("Context.End:TimestampDisjoint") >= 0);
        Assert.True(harness.FindEventIndex("Context.End:Event") >= 0);
        Assert.Equal(1, device.InFlightCount);

        device.WaitIdle();
        Assert.Equal(0, device.InFlightCount);
    }

    [Fact]
    public void Resize_failure_clears_size_so_stale_dimensions_are_not_reused()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        var surface = new FakeWin32Surface(new PixelSize(400, 300));
        using var swapchain = (D3D11Swapchain)device.CreateSwapchain(surface);

        _ = swapchain.AcquireNextTexture();
        harness.ResizeBuffersResult = D3D11Constants.DxgiErrorInvalidCall;

        Assert.Throws<GpuException>(() => swapchain.Resize(new PixelSize(640, 480)));
        Assert.True(swapchain.Size.IsEmpty);
        Assert.Null(swapchain.AcquireNextTexture());
        Assert.Equal(0, harness.LiveBackBufferCount);
        Assert.Equal(0, harness.LiveBackBufferRtvCount);
    }

    [Fact]
    public void Rapid_resize_storm_with_offscreen_drop_shadow_passes_keeps_d3d11_contract_intact()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        var surface = new FakeWin32Surface(new PixelSize(400, 300));
        using var backend = new GpuRenderBackend(device, ownsDevice: false);
        using var target = backend.CreateRenderTarget(device.CreateSwapchain(surface), 1.0);

        // 模拟带 DropShadow 离屏滤镜的卡片在高频连续 Resize 风暴下交替渲染。
        for (int i = 0; i < 20; i++)
        {
            var size = new PixelSize(360 + i * 17, 240 + (i % 5) * 23);
            harness.ClearEvents();
            target.Resize(size, 1.0);
            surface.CurrentSize = size;

            int flushIdx = harness.FindEventIndex("Context.Flush");
            int resizeIdx = harness.FindEventIndex($"SwapChain.ResizeBuffers:{size.Width}x{size.Height}");
            Assert.True(flushIdx >= 0 && resizeIdx > flushIdx);
            Assert.Equal(0, harness.LiveBackBufferCount);
            Assert.Equal(0, harness.LiveBackBufferRtvCount);

            var dc = new DrawingContext();
            dc.FillRect(new Rect(0, 0, size.Width, size.Height), Color.White);
            var cardRect = new Rect(20 + i * 2, 20, 140, 90);
            dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, cardRect, new Filter(FilterOperation.DropShadow(0, 4, 8, Color.Parse("#0000005a")))));
            dc.FillRoundRect(new RoundRect(cardRect, 12), Color.Parse("#3b82f6"));
            dc.PopLayer();
            var list = dc.Finish();
            target.Render(list, new RenderOptions(Color.White));
            Assert.True(target.LastFramePresented);
        }
    }

    [Fact]
    public void GpuSurfaceRenderTarget_defers_reentrant_resize_during_render_and_applies_after_submit()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        var surface = new FakeWin32Surface(new PixelSize(400, 300));
        using var backend = new GpuRenderBackend(device, ownsDevice: false);
        using var target = backend.CreateRenderTarget(device.CreateSwapchain(surface), 1.0);

        bool reentered = false;
        harness.OnPresent = () =>
        {
            if (reentered) return;
            reentered = true;
            // 模拟 Present 期间驱动/平台消息循环同步重入 Resize。
            target.Resize(new PixelSize(640, 480), 1.5);
            Assert.Equal(new PixelSize(400, 300), target.PixelSize);
            Assert.DoesNotContain(harness.Events, e => e.StartsWith("SwapChain.ResizeBuffers:", StringComparison.Ordinal));
        };

        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 400, 300), Color.White);
        var list = dc.Finish();

        harness.ClearEvents();
        target.Render(list, new RenderOptions(Color.White));

        Assert.True(reentered);
        Assert.Equal(new PixelSize(640, 480), target.PixelSize);
        Assert.Equal(1.5, target.Scale);

        int presentIdx = harness.FindEventIndex("SwapChain.Present");
        int flushIdx = harness.FindEventIndex("Context.Flush");
        int resizeIdx = harness.FindEventIndex("SwapChain.ResizeBuffers:640x480");
        Assert.True(presentIdx >= 0);
        Assert.True(flushIdx > presentIdx);
        Assert.True(resizeIdx > flushIdx);
    }

    /// <summary>#192：激进回收释放全部空闲临时资源，并在解绑与 Flush 之后请求驱动归还内存。</summary>
    [Fact]
    public void Aggressive_trim_releases_idle_resources_then_unbinds_flushes_and_trims_the_driver()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        using var target = CreateTarget(device);
        SubmitFrame(device, target, readback: true);
        Assert.Equal(1, device.InFlightCount);

        harness.ClearEvents();
        device.TrimMemory(aggressive: true);

        Assert.Equal(0, device.InFlightCount);
        Assert.Equal(0, device.UploadChunkCount);
        Assert.Equal(0, device.UploadChunkBytes);
        int clearStateIdx = harness.FindEventIndex("Context.ClearState");
        int flushIdx = harness.FindEventIndex("Context.Flush");
        int trimIdx = harness.FindEventIndex("DxgiDevice.Trim");
        Assert.True(clearStateIdx >= 0 && flushIdx > clearStateIdx && trimIdx > flushIdx);
        foreach (string idle in new[] { "Release:Buffer", "Release:Texture", "Release:QueryEvent", "Release:QueryTimestamp", "Release:QueryTimestampDisjoint" })
        {
            int idx = harness.FindEventIndex(idle);
            Assert.True(idx >= 0 && idx < flushIdx, idle + " must happen before the flush.");
        }
        Assert.Equal(harness.Events.Count - 1, harness.FindEventIndex("Release:DxgiDevice"));

        // 回收后可以继续渲染，临时资源按需重建。
        SubmitFrame(device, target, readback: false);
        Assert.Equal(1, device.UploadChunkCount);
    }

    /// <summary>#192：后端必须先释放缓存的图片纹理，再让设备回收，否则这些纹理的内存不会归还。</summary>
    [Fact]
    public void Backend_trim_releases_cached_textures_before_trimming_the_driver()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        using var backend = new GpuRenderBackend(device, ownsDevice: false);
        using var target = backend.CreateOffscreenTarget(new PixelSize(64, 64), 1);
        using var picture = new Bitmap(new PixelSize(64, 64), PixelFormat.Bgra8888);
        var dc = new DrawingContext();
        dc.DrawImage(picture, new Rect(0, 0, 64, 64), ImageSampling.Nearest, 1);
        target.Render(dc.Finish(), new RenderOptions(Color.White));
        Assert.True(backend.Statistics.ImageTextures > 0);

        harness.ClearEvents();
        backend.TrimMemory(aggressive: true);

        Assert.Equal(0, backend.Statistics.ImageTextures);
        int trimIdx = harness.FindEventIndex("DxgiDevice.Trim");
        Assert.True(harness.FindEventIndex("Release:Texture") >= 0);
        Assert.True(harness.Events.LastIndexOf("Release:Texture") < harness.FindEventIndex("Context.Flush"));
        Assert.True(trimIdx > harness.FindEventIndex("Context.Flush"));
    }

    [Fact]
    public void Non_aggressive_trim_recycles_completed_work_without_touching_the_driver()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        using var target = CreateTarget(device);
        SubmitFrame(device, target, readback: false);

        harness.ClearEvents();
        device.TrimMemory();

        Assert.Equal(0, device.InFlightCount);
        Assert.Equal(1, device.UploadChunkCount);
        Assert.Equal(-1, harness.FindEventIndex("Context.ClearState"));
        Assert.Equal(-1, harness.FindEventIndex("Context.Flush"));
        Assert.Equal(-1, harness.FindEventIndex("DxgiDevice.Trim"));
    }

    /// <summary>命令直接录制在立即上下文里：录制中途回收不得清掉管线绑定；弃置或提交后恢复完整回收。</summary>
    [Fact]
    public void Aggressive_trim_keeps_context_state_while_a_command_list_is_recording()
    {
        using var harness = new FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        using var target = CreateTarget(device);

        using (var cl = device.BeginCommands())
        {
            var pass = cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, Color.White));
            harness.ClearEvents();
            device.TrimMemory(aggressive: true);
            Assert.Equal(-1, harness.FindEventIndex("Context.ClearState"));
            Assert.Equal(-1, harness.FindEventIndex("DxgiDevice.Trim"));
            pass.End();
            cl.Submit();
        }
        device.TrimMemory(aggressive: true);
        Assert.True(harness.FindEventIndex("DxgiDevice.Trim") >= 0);

        device.BeginCommands().Dispose();
        harness.ClearEvents();
        device.TrimMemory(aggressive: true);
        Assert.True(harness.FindEventIndex("DxgiDevice.Trim") >= 0);
    }

    /// <summary>Windows 8.1 之前没有 IDXGIDevice3：其余回收照常进行。</summary>
    [Fact]
    public void Aggressive_trim_works_without_IDXGIDevice3()
    {
        using var harness = new FakeD3D11ComHarness { SupportsDxgiDevice3 = false };
        using var device = harness.CreateDevice();
        using var target = CreateTarget(device);
        SubmitFrame(device, target, readback: false);

        harness.ClearEvents();
        device.TrimMemory(aggressive: true);

        Assert.Equal(0, device.UploadChunkCount);
        Assert.True(harness.FindEventIndex("Context.Flush") >= 0);
        Assert.Equal(-1, harness.FindEventIndex("DxgiDevice.Trim"));
    }

    static GpuTexture CreateTarget(D3D11Device device) =>
        device.CreateTexture(new GpuTextureDesc(64, 64, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

    static void SubmitFrame(D3D11Device device, GpuTexture target, bool readback)
    {
        using var cl = device.BeginCommands();
        cl.Upload(new byte[64]);
        cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, Color.White)).End();
        var pixels = readback ? cl.ReadTexture(target, new PixelRect(0, 0, 64, 64)) : null;
        cl.Submit();
        pixels?.Dispose();
    }

    sealed class FakeWin32Surface : NativeSurface, IWin32WindowSurface
    {
        public FakeWin32Surface(PixelSize size) => CurrentSize = size;
        public IntPtr Hwnd => new IntPtr(0x1234);
        public long ResetGeneration { get; set; }
        public long PresentationResetGeneration => ResetGeneration;
        public PixelSize CurrentSize { get; set; }
        public override PixelSize Size => CurrentSize;
        public override double Scale => 1.0;
    }

    /// <summary>
    /// 在托管测试进程中构造符合 D3D11 / DXGI 二进制 vtable 布局的伪 COM 对象，
    /// 直接承接 <see cref="Com"/> 的 <c>delegate* unmanaged[Stdcall]</c> 调用并记录精确时序。
    /// </summary>
    internal sealed unsafe class FakeD3D11ComHarness : IDisposable
    {
        enum ObjectKind
        {
            Device = 1,
            Context = 2,
            Factory = 3,
            SwapChain = 4,
            BackBuffer = 5,
            BackBufferRtv = 6,
            Texture = 7,
            Srv = 8,
            Rtv = 9,
            Buffer = 10,
            State = 11,
            QueryEvent = 12,
            QueryTimestamp = 13,
            QueryTimestampDisjoint = 14,
            DxgiDevice = 15,
            Multithread = 16,
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ComObject
        {
            public IntPtr Vtable;
            public int Kind;
            public int RefCount;
            public IntPtr Harness;
        }

        static readonly IntPtr s_unknownVtable = AllocUnknownVtable();
        static readonly IntPtr s_deviceVtable = AllocDeviceVtable();
        static readonly IntPtr s_contextVtable = AllocContextVtable();
        static readonly IntPtr s_factoryVtable = AllocFactoryVtable();
        static readonly IntPtr s_swapChainVtable = AllocSwapChainVtable();
        static readonly IntPtr s_dxgiDeviceVtable = AllocDxgiDeviceVtable();
        static readonly IntPtr s_multithreadVtable = AllocMultithreadVtable();

        readonly GCHandle _selfHandle;
        readonly List<IntPtr> _allocations = new();
        readonly IntPtr _mapScratch;
        readonly IntPtr _devicePtr;
        readonly IntPtr _contextPtr;
        readonly IntPtr _factoryPtr;
        bool _disposed;

        public FakeD3D11ComHarness()
        {
            _selfHandle = GCHandle.Alloc(this);
            _mapScratch = (IntPtr)NativeMemory.AllocZeroed(1 << 20);
            _devicePtr = CreateObject(s_deviceVtable, ObjectKind.Device);
            _contextPtr = CreateObject(s_contextVtable, ObjectKind.Context);
            _factoryPtr = CreateObject(s_factoryVtable, ObjectKind.Factory);
        }

        public List<string> Events { get; } = new();
        public int LiveBackBufferCount { get; private set; }
        public int LiveBackBufferRtvCount { get; private set; }
        public int PresentResult { get; set; } = D3D11Constants.S_OK;
        public int ResizeBuffersResult { get; set; } = D3D11Constants.S_OK;
        public bool SupportsDxgiDevice3 { get; init; } = true;
        public bool RejectNullSrvDesc { get; init; }
        public bool RejectExplicitSrvDesc { get; init; }
        public int CreateSrvCallCount { get; private set; }
        public D3D11ShaderResourceViewDesc? LastSrvDesc { get; private set; }
        public Action? OnPresent { get; set; }

        public D3D11Device CreateDevice() =>
            new D3D11Device(_devicePtr, _contextPtr, _factoryPtr, "Fake D3D11", new byte[8])
            {
                RunInBackground = static _ => { }, // 伪 COM 对象与事件记录不是线程安全的
            };

        public void ClearEvents() => Events.Clear();

        public int FindEventIndex(string name) => Events.IndexOf(name);

        IntPtr CreateObject(IntPtr vtable, ObjectKind kind)
        {
            var ptr = (ComObject*)NativeMemory.AllocZeroed((nuint)sizeof(ComObject));
            ptr->Vtable = vtable;
            ptr->Kind = (int)kind;
            ptr->RefCount = 1;
            ptr->Harness = GCHandle.ToIntPtr(_selfHandle);
            _allocations.Add((IntPtr)ptr);
            if (kind == ObjectKind.BackBuffer) LiveBackBufferCount++;
            else if (kind == ObjectKind.BackBufferRtv) LiveBackBufferRtvCount++;
            return (IntPtr)ptr;
        }

        static FakeD3D11ComHarness FromObj(IntPtr obj) =>
            (FakeD3D11ComHarness)GCHandle.FromIntPtr(((ComObject*)obj)->Harness).Target!;

        static ObjectKind KindOf(IntPtr obj) => (ObjectKind)((ComObject*)obj)->Kind;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            for (int i = 0; i < _allocations.Count; i++)
                NativeMemory.Free((void*)_allocations[i]);
            _allocations.Clear();
            NativeMemory.Free((void*)_mapScratch);
            if (_selfHandle.IsAllocated) _selfHandle.Free();
        }

        // ---------------------------------------------------------------- vtable allocations

        static IntPtr AllocVtable(int slots)
        {
            var vt = (IntPtr*)NativeMemory.AllocZeroed((nuint)(slots * IntPtr.Size));
            vt[D3D11Vtables.IUnknown.QueryInterface] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&Unknown_QueryInterface;
            vt[D3D11Vtables.IUnknown.AddRef] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Unknown_AddRef;
            vt[D3D11Vtables.IUnknown.Release] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Unknown_Release;
            return (IntPtr)vt;
        }

        static IntPtr AllocUnknownVtable() => AllocVtable(3);

        static IntPtr AllocDeviceVtable()
        {
            var vt = (IntPtr*)AllocVtable(43);
            vt[D3D11Vtables.Device.CreateBuffer] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, D3D11BufferDesc*, D3D11SubresourceData*, IntPtr*, int>)&Device_CreateBuffer;
            vt[D3D11Vtables.Device.CreateTexture2D] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, D3D11Texture2DDesc*, D3D11SubresourceData*, IntPtr*, int>)&Device_CreateTexture2D;
            vt[D3D11Vtables.Device.CreateShaderResourceView] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D3D11ShaderResourceViewDesc*, IntPtr*, int>)&Device_CreateSrv;
            vt[D3D11Vtables.Device.CreateRenderTargetView] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)&Device_CreateRtv;
            vt[D3D11Vtables.Device.CreateVertexShader] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, UIntPtr, IntPtr, IntPtr*, int>)&Device_CreateShader;
            vt[D3D11Vtables.Device.CreatePixelShader] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, UIntPtr, IntPtr, IntPtr*, int>)&Device_CreateShader;
            vt[D3D11Vtables.Device.CreateBlendState] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, D3D11BlendDesc*, IntPtr*, int>)&Device_CreateBlendState;
            vt[D3D11Vtables.Device.CreateRasterizerState] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, D3D11RasterizerDesc*, IntPtr*, int>)&Device_CreateRasterizerState;
            vt[D3D11Vtables.Device.CreateSamplerState] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, D3D11SamplerDesc*, IntPtr*, int>)&Device_CreateSamplerState;
            vt[D3D11Vtables.Device.CreateQuery] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, D3D11QueryDesc*, IntPtr*, int>)&Device_CreateQuery;
            vt[D3D11Vtables.Device.OpenSharedResource] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)&Device_OpenSharedResource;
            vt[D3D11Vtables.Device.GetDeviceRemovedReason] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Device_GetDeviceRemovedReason;
            return (IntPtr)vt;
        }

        static IntPtr AllocDxgiDeviceVtable()
        {
            var vt = (IntPtr*)AllocVtable(18);
            vt[D3D11Vtables.DxgiDevice3.Trim] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, void>)&DxgiDevice_Trim;
            return (IntPtr)vt;
        }

        static IntPtr AllocMultithreadVtable()
        {
            var vt = (IntPtr*)AllocVtable(7);
            vt[D3D11Vtables.Multithread.SetMultithreadProtected] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, int>)&Multithread_SetProtected;
            return (IntPtr)vt;
        }

        static IntPtr AllocContextVtable()
        {
            var vt = (IntPtr*)AllocVtable(115);
            vt[D3D11Vtables.Context.VSSetConstantBuffers] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)&Context_NoOpSlotPtrs;
            vt[D3D11Vtables.Context.PSSetShaderResources] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)&Context_NoOpSlotPtrs;
            vt[D3D11Vtables.Context.PSSetShader] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)&Context_NoOpShader;
            vt[D3D11Vtables.Context.PSSetSamplers] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)&Context_NoOpSlotPtrs;
            vt[D3D11Vtables.Context.VSSetShader] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)&Context_NoOpShader;
            vt[D3D11Vtables.Context.Map] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, D3D11MappedSubresource*, int>)&Context_Map;
            vt[D3D11Vtables.Context.Unmap] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)&Context_Unmap;
            vt[D3D11Vtables.Context.PSSetConstantBuffers] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)&Context_NoOpSlotPtrs;
            vt[D3D11Vtables.Context.DrawInstanced] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void>)&Context_DrawInstanced;
            vt[D3D11Vtables.Context.IASetPrimitiveTopology] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, void>)&Context_NoOpInt;
            vt[D3D11Vtables.Context.VSSetShaderResources] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)&Context_NoOpSlotPtrs;
            vt[D3D11Vtables.Context.Begin] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)&Context_Begin;
            vt[D3D11Vtables.Context.End] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)&Context_End;
            vt[D3D11Vtables.Context.GetData] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)&Context_GetData;
            vt[D3D11Vtables.Context.OMSetRenderTargets] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)&Context_OMSetRenderTargets;
            vt[D3D11Vtables.Context.OMSetBlendState] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, uint, void>)&Context_OMSetBlendState;
            vt[D3D11Vtables.Context.RSSetState] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)&Context_NoOpPtr;
            vt[D3D11Vtables.Context.RSSetViewports] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11Viewport*, void>)&Context_NoOpViewports;
            vt[D3D11Vtables.Context.RSSetScissorRects] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11Rect*, void>)&Context_NoOpRects;
            vt[D3D11Vtables.Context.CopySubresourceRegion] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11Box*, void>)&Context_CopySubresourceRegion;
            vt[D3D11Vtables.Context.UpdateSubresource] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, D3D11Box*, void*, uint, uint, void>)&Context_UpdateSubresource;
            vt[D3D11Vtables.Context.ClearRenderTargetView] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)&Context_ClearRtv;
            vt[D3D11Vtables.Context.ClearState] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, void>)&Context_ClearState;
            vt[D3D11Vtables.Context.Flush] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, void>)&Context_Flush;
            return (IntPtr)vt;
        }

        static IntPtr AllocFactoryVtable()
        {
            var vt = (IntPtr*)AllocVtable(25);
            vt[D3D11Vtables.Factory2.CreateSwapChainForHwnd] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, DxgiSwapChainDesc1*, IntPtr, IntPtr, IntPtr*, int>)&Factory_CreateSwapChainForHwnd;
            return (IntPtr)vt;
        }

        static IntPtr AllocSwapChainVtable()
        {
            var vt = (IntPtr*)AllocVtable(18);
            vt[D3D11Vtables.SwapChain.Present] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)&SwapChain_Present;
            vt[D3D11Vtables.SwapChain.GetBuffer] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)&SwapChain_GetBuffer;
            vt[D3D11Vtables.SwapChain.ResizeBuffers] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, int, uint, int>)&SwapChain_ResizeBuffers;
            return (IntPtr)vt;
        }

        // ---------------------------------------------------------------- IUnknown

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Unknown_QueryInterface(IntPtr self, Guid* iid, IntPtr* result)
        {
            var h = FromObj(self);
            if (KindOf(self) == ObjectKind.Device && *iid == D3D11Iids.IdxgiDevice3 && h.SupportsDxgiDevice3)
            {
                *result = h.CreateObject(s_dxgiDeviceVtable, ObjectKind.DxgiDevice);
                return 0;
            }
            if (KindOf(self) == ObjectKind.Device && *iid == D3D11Iids.Id3D10Multithread)
            {
                *result = h.CreateObject(s_multithreadVtable, ObjectKind.Multithread);
                return 0;
            }
            *result = IntPtr.Zero;
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void DxgiDevice_Trim(IntPtr self) =>
            FromObj(self).Events.Add("DxgiDevice.Trim");

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Multithread_SetProtected(IntPtr self, int enable)
        {
            FromObj(self).Events.Add("Multithread.SetProtected:" + (enable != 0));
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static uint Unknown_AddRef(IntPtr self) => (uint)++((ComObject*)self)->RefCount;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static uint Unknown_Release(IntPtr self)
        {
            var obj = (ComObject*)self;
            int count = --obj->RefCount;
            if (count == 0)
            {
                var h = FromObj(self);
                var kind = (ObjectKind)obj->Kind;
                if (kind == ObjectKind.BackBuffer) h.LiveBackBufferCount--;
                else if (kind == ObjectKind.BackBufferRtv) h.LiveBackBufferRtvCount--;
                h.Events.Add("Release:" + kind);
            }
            return count > 0 ? (uint)count : 0u;
        }

        // ---------------------------------------------------------------- ID3D11Device

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_CreateBuffer(IntPtr self, D3D11BufferDesc* desc, D3D11SubresourceData* init, IntPtr* result)
        {
            *result = FromObj(self).CreateObject(s_unknownVtable, ObjectKind.Buffer);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_CreateTexture2D(IntPtr self, D3D11Texture2DDesc* desc, D3D11SubresourceData* init, IntPtr* result)
        {
            *result = FromObj(self).CreateObject(s_unknownVtable, ObjectKind.Texture);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_CreateSrv(IntPtr self, IntPtr resource, D3D11ShaderResourceViewDesc* desc, IntPtr* result)
        {
            var h = FromObj(self);
            h.CreateSrvCallCount++;
            h.LastSrvDesc = desc != null ? *desc : null;
            if (desc == null && h.RejectNullSrvDesc)
            {
                *result = IntPtr.Zero;
                return unchecked((int)0x80070057); // E_INVALIDARG
            }
            if (desc != null && h.RejectExplicitSrvDesc)
            {
                *result = IntPtr.Zero;
                return unchecked((int)0x80070057); // E_INVALIDARG
            }
            *result = h.CreateObject(s_unknownVtable, ObjectKind.Srv);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_OpenSharedResource(IntPtr self, IntPtr handle, Guid* iid, IntPtr* result)
        {
            *result = FromObj(self).CreateObject(s_unknownVtable, ObjectKind.Texture);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_CreateRtv(IntPtr self, IntPtr resource, IntPtr desc, IntPtr* result)
        {
            var h = FromObj(self);
            var kind = KindOf(resource) == ObjectKind.BackBuffer ? ObjectKind.BackBufferRtv : ObjectKind.Rtv;
            *result = h.CreateObject(s_unknownVtable, kind);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_CreateShader(IntPtr self, IntPtr bytecode, UIntPtr size, IntPtr linkage, IntPtr* result)
        {
            *result = FromObj(self).CreateObject(s_unknownVtable, ObjectKind.State);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_CreateBlendState(IntPtr self, D3D11BlendDesc* desc, IntPtr* result)
        {
            *result = FromObj(self).CreateObject(s_unknownVtable, ObjectKind.State);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_CreateRasterizerState(IntPtr self, D3D11RasterizerDesc* desc, IntPtr* result)
        {
            *result = FromObj(self).CreateObject(s_unknownVtable, ObjectKind.State);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_CreateSamplerState(IntPtr self, D3D11SamplerDesc* desc, IntPtr* result)
        {
            *result = FromObj(self).CreateObject(s_unknownVtable, ObjectKind.State);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_CreateQuery(IntPtr self, D3D11QueryDesc* desc, IntPtr* result)
        {
            var kind = desc->Query switch
            {
                D3D11Constants.QueryEvent => ObjectKind.QueryEvent,
                D3D11Constants.QueryTimestampDisjoint => ObjectKind.QueryTimestampDisjoint,
                _ => ObjectKind.QueryTimestamp,
            };
            *result = FromObj(self).CreateObject(s_unknownVtable, kind);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Device_GetDeviceRemovedReason(IntPtr self) => 0;

        // ---------------------------------------------------------------- ID3D11DeviceContext

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_NoOpSlotPtrs(IntPtr self, uint start, uint count, IntPtr* ptrs) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_NoOpShader(IntPtr self, IntPtr shader, IntPtr classInstances, uint count) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_NoOpInt(IntPtr self, int value) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_NoOpPtr(IntPtr self, IntPtr value) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_NoOpViewports(IntPtr self, uint count, D3D11Viewport* viewports) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_NoOpRects(IntPtr self, uint count, D3D11Rect* rects) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Context_Map(IntPtr self, IntPtr resource, uint subresource, int mapType, uint flags, D3D11MappedSubresource* mapped)
        {
            mapped->Data = FromObj(self)._mapScratch;
            mapped->RowPitch = 0;
            mapped->DepthPitch = 0;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_Unmap(IntPtr self, IntPtr resource, uint subresource) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_DrawInstanced(IntPtr self, uint vc, uint ic, uint sv, uint si) =>
            FromObj(self).Events.Add("Context.DrawInstanced");

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_Begin(IntPtr self, IntPtr async)
        {
            var h = FromObj(self);
            h.Events.Add(KindOf(async) == ObjectKind.QueryTimestampDisjoint ? "Context.Begin:TimestampDisjoint" : "Context.Begin");
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_End(IntPtr self, IntPtr async)
        {
            var h = FromObj(self);
            string tag = KindOf(async) switch
            {
                ObjectKind.QueryEvent => "Context.End:Event",
                ObjectKind.QueryTimestampDisjoint => "Context.End:TimestampDisjoint",
                _ => "Context.End:TimestampEnd",
            };
            h.Events.Add(tag);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Context_GetData(IntPtr self, IntPtr async, void* data, uint size, uint flags)
        {
            var h = FromObj(self);
            var kind = KindOf(async);
            if (kind == ObjectKind.QueryEvent)
            {
                h.Events.Add("Context.GetData:Event");
                if (data != null && size >= 4) *(int*)data = 1;
            }
            else if (kind == ObjectKind.QueryTimestampDisjoint && data != null && size >= (uint)sizeof(D3D11QueryTimestampDisjoint))
            {
                *(D3D11QueryTimestampDisjoint*)data = new D3D11QueryTimestampDisjoint { Frequency = 1_000_000, Disjoint = 0 };
            }
            else if (data != null && size >= 8)
            {
                *(ulong*)data = 1000;
            }
            return D3D11Constants.S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_OMSetRenderTargets(IntPtr self, uint count, IntPtr* views, IntPtr dsv)
        {
            var h = FromObj(self);
            h.Events.Add(count == 0 && views == null && dsv == IntPtr.Zero
                ? "Context.OMSetRenderTargets:Unbind"
                : $"Context.OMSetRenderTargets:{count}");
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_OMSetBlendState(IntPtr self, IntPtr state, float* factor, uint mask) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_CopySubresourceRegion(IntPtr self, IntPtr dst, uint dstSub, uint x, uint y, uint z, IntPtr src, uint srcSub, D3D11Box* box) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_UpdateSubresource(IntPtr self, IntPtr dst, uint sub, D3D11Box* box, void* data, uint rowPitch, uint depthPitch) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_ClearRtv(IntPtr self, IntPtr view, float* color) =>
            FromObj(self).Events.Add("Context.ClearRenderTargetView");

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_ClearState(IntPtr self) =>
            FromObj(self).Events.Add("Context.ClearState");

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static void Context_Flush(IntPtr self) =>
            FromObj(self).Events.Add("Context.Flush");

        // ---------------------------------------------------------------- IDXGIFactory2 / IDXGISwapChain

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Factory_CreateSwapChainForHwnd(IntPtr self, IntPtr device, IntPtr hwnd, DxgiSwapChainDesc1* desc, IntPtr fs, IntPtr restrict, IntPtr* result)
        {
            *result = FromObj(self).CreateObject(s_swapChainVtable, ObjectKind.SwapChain);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int SwapChain_Present(IntPtr self, uint syncInterval, uint flags)
        {
            var h = FromObj(self);
            h.Events.Add("SwapChain.Present");
            h.OnPresent?.Invoke();
            return h.PresentResult;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int SwapChain_GetBuffer(IntPtr self, uint buffer, Guid* iid, IntPtr* surface)
        {
            *surface = FromObj(self).CreateObject(s_unknownVtable, ObjectKind.BackBuffer);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int SwapChain_ResizeBuffers(IntPtr self, uint count, uint width, uint height, int format, uint flags)
        {
            var h = FromObj(self);
            h.Events.Add($"SwapChain.ResizeBuffers:{width}x{height}");
            return h.ResizeBuffersResult;
        }
    }
}
