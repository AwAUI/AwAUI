using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>
/// 延迟创建的窗口后端：在拿不到 EGL 原生窗口表面（或没有 EGL）时必须退回软件而不是抛异常。
/// 这里用不提供任何原生表面特性的假表面，因此在没有 EGL 的机器（macOS）上也能验证回退路径。
/// </summary>
public class GlesRenderBackendTests
{
    [Fact]
    public void Deferred_backend_without_gpu_preference_is_the_software_backend()
    {
        using var backend = GlesRenderer.CreateDeferred(preferGpu: false);
        Assert.IsType<SoftwareRenderBackend>(backend);
        Assert.False(backend.Capabilities.HasFlag(BackendCapabilities.Gpu));
    }

    [Fact]
    public void Lazy_backend_falls_back_to_software_when_the_surface_has_no_egl_native_window()
    {
        // 在有 EGL 的 Linux/Mesa 环境下，CreateRenderTarget 会对 EGL_DEFAULT_DISPLAY 做一次初始化并在失败时 Terminate；
        // 必须序列化到共享 GL 线程并重置共享后端，避免与并行测试类竞态导致其他测试的 EGLDisplay 被意外终止。
        GlesTestSupport.Run(() =>
        {
            GlesTestSupport.ResetBackend();
            try
            {
                using var backend = new GlesRenderBackend();
                Assert.False(backend.IsSoftwareFallback);
                Assert.Null(backend.Device);   // 设备在第一次 CreateRenderTarget 之前不创建

                var surface = new FakeSurface(new PixelSize(8, 8));
                using var target = backend.CreateRenderTarget(surface);

                Assert.True(backend.IsSoftwareFallback);
                Assert.Equal(GlesRenderBackend.InitializationFailedCode, backend.FallbackCode);
                Assert.False(string.IsNullOrEmpty(backend.FallbackReason));
                Assert.False(backend.Capabilities.HasFlag(BackendCapabilities.Gpu));
                Assert.Equal(new PixelSize(8, 8), target.PixelSize);

                // 回退后的目标就是软件目标：可以正常渲染（这里只验证不抛异常）。
                target.Render(DisplayList.Empty, new RenderOptions(new Color(1f, 0f, 0f)));
                Assert.False(backend.CapturePresentedFrames);
                Assert.Null(backend.ReadPresentedFrame());
            }
            finally
            {
                GlesTestSupport.ResetBackend();
            }
        });
    }

    sealed class FakeSurface : NativeSurface, IFramebufferSurface
    {
        readonly byte[] _pixels;

        public FakeSurface(PixelSize size)
        {
            Size = size;
            _pixels = new byte[size.Width * size.Height * 4];
        }

        public override PixelSize Size { get; }
        public override double Scale => 1;

        public ILockedFramebuffer Lock() => new Locked(_pixels, Size);

        sealed class Locked : ILockedFramebuffer
        {
            readonly byte[] _pixels;
            readonly System.Runtime.InteropServices.GCHandle _handle;

            public Locked(byte[] pixels, PixelSize size)
            {
                _pixels = pixels;
                _handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
                Size = size;
            }

            public IntPtr Address => _handle.AddrOfPinnedObject();
            public PixelSize Size { get; }
            public int RowBytes => Size.Width * 4;
            public PixelFormat Format => PixelFormat.Rgba8888;
            public void Dispose() => _handle.Free();
        }
    }

    /// <summary>
    /// 单个 EGL 设备只能服务一种视觉：第二个窗口的 VisualID 与设备的 config 不同时，只让该窗口回退软件，
    /// 后端（及其他窗口）继续使用 GPU，并上报独立的 <see cref="GlesRenderBackend.VisualMismatchCode"/>。
    /// 用假的 <see cref="IX11WindowSurface"/> 指向真实的 X 显示，设备可以创建，但不需要真实窗口或合成器。
    /// </summary>
    [GlesFact]
    public void A_single_gl_error_redraws_the_frame_on_the_gpu()
    {
        GlesTestSupport.Run(() =>
        {
            GlesTestSupport.ResetBackend();
            try
            {
                using var backend = new GlesRenderBackend(GlesTestSupport.Backend);
                var messages = new List<string>();
                backend.Degraded += messages.Add;
                using var target = backend.CreateOffscreenTarget(new PixelSize(16, 16), 1);
                var context = new DrawingContext();
                context.FillRect(new Rect(0, 0, 16, 16), Color.FromRgb(0, 255, 0));
                var frame = context.Finish();

                backend.Device!.Gl.Enable(0xFFFF);   // 无效枚举：留下一个待报告的 GL 错误，由这一帧的检查抛出
                target.Render(frame, new RenderOptions(Color.White));

                Assert.False(backend.IsSoftwareFallback);
                Assert.Contains(messages, m => m.Contains(GlesRenderBackend.RenderFailedCode, StringComparison.Ordinal));
                var pixel = new byte[4];
                target.ReadPixels(new PixelRect(8, 8, 1, 1), pixel, PixelFormat.Rgba8888);
                Assert.Equal(new byte[] { 0, 255, 0, 255 }, pixel);
            }
            finally
            {
                GlesTestSupport.ResetBackend();
            }
        });
    }

    [GlesFact]
    public void Device_loss_still_switches_to_software_immediately()
    {
        GlesTestSupport.Run(() =>
        {
            GlesTestSupport.ResetBackend();
            try
            {
                using var backend = new GlesRenderBackend(GlesTestSupport.Backend);
                using var target = backend.CreateOffscreenTarget(new PixelSize(16, 16), 1);
                var context = new DrawingContext();
                context.FillRect(new Rect(0, 0, 16, 16), Color.FromRgb(0, 255, 0));
                backend.SimulateDeviceLoss();
                target.Render(context.Finish(), new RenderOptions(Color.White));
                Assert.Equal(GlesRenderBackend.DeviceLostCode, backend.FallbackCode);
            }
            finally
            {
                GlesTestSupport.ResetBackend();
            }
        });
    }

    [Fact]
    public void Failure_budget_gives_up_on_repeated_failures_only()
    {
        var budget = new GlesFailureBudget();
        Assert.False(budget.RecordFailure());
        budget.RecordSuccess();                       // 隔着零星成功帧的失败仍算反复失败
        Assert.False(budget.RecordFailure());
        Assert.True(budget.RecordFailure());

        budget = new GlesFailureBudget();
        for (int round = 0; round < 10; round++)
        {
            Assert.False(budget.RecordFailure());
            for (int i = 0; i < GlesFailureBudget.RecoveryFrames; i++) budget.RecordSuccess();
            Assert.Equal(0, budget.Failures);
        }
    }

    [GlesX11Fact]
    public void Visual_mismatch_only_falls_back_that_window_and_keeps_the_backend_on_gpu()
    {
        GlesTestSupport.Run(() =>
        {
            GlesTestSupport.ResetBackend();
            IntPtr display = X11TestInterop.XOpenDisplay(null);
            Assert.True(display != IntPtr.Zero, "XOpenDisplay failed");
            try
            {
                IntPtr root = X11TestInterop.XDefaultRootWindow(display);

                // 设备用“视觉未知”的假表面创建：CreateForSurface 只用到 Display*，
                // 这里刻意不创建窗口表面（root 句柄仅用于非零检查）。
                var deviceSurface = new FakeX11Surface(display, root, IntPtr.Zero, new PixelSize(8, 8));
                GlesDevice device = GlesDevice.CreateForSurface(deviceSurface);
                using var backend = new GlesRenderBackend(new GpuRenderBackend(device));

                string? reportedCode = null;
                backend.WindowFallback += code => reportedCode = code;
                var diagnostics = new List<string>();
                backend.Degraded += diagnostics.Add;

                // 第二个窗口声明一个不同的视觉：与设备上下文的 EGL config 不匹配。
                var windowSurface = new FakeX11Surface(display, root, (IntPtr)0xDEAD, new PixelSize(8, 8));
                using var target = backend.CreateRenderTarget(windowSurface);

                Assert.False(backend.IsSoftwareFallback);
                Assert.Null(backend.FallbackCode);
                Assert.NotNull(backend.Device);
                Assert.True(backend.Capabilities.HasFlag(BackendCapabilities.Gpu));
                Assert.Equal(GlesRenderBackend.VisualMismatchCode, backend.LastWindowFallbackCode);
                Assert.False(string.IsNullOrEmpty(backend.LastWindowFallbackReason));
                Assert.Equal(GlesRenderBackend.VisualMismatchCode, reportedCode);
                Assert.Contains(diagnostics, message => message.Contains(GlesRenderBackend.VisualMismatchCode, StringComparison.Ordinal));
                Assert.IsNotType<GlesFallbackRenderTarget>(target);   // 这个窗口得到的是软件目标

                // 该窗口仍能正常软件渲染（清成不透明红色）。
                var pixels = new byte[8 * 8 * 4];
                target.Render(DisplayList.Empty, new RenderOptions(new Color(1f, 0f, 0f)));
                target.ReadPixels(new PixelRect(0, 0, 8, 8), pixels, PixelFormat.Rgba8888);
                Assert.Equal(255, pixels[0]);

                // 后端没有整体降级：离屏目标仍由 GPU 创建。
                using var offscreen = backend.CreateOffscreenTarget(new PixelSize(8, 8), 1);
                var fallbackTarget = Assert.IsType<GlesFallbackRenderTarget>(offscreen);
                Assert.True(fallbackTarget.IsGpu);
            }
            finally
            {
                X11TestInterop.XCloseDisplay(display);
                GlesTestSupport.ResetBackend();
            }
        });
    }

    sealed class FakeX11Surface : NativeSurface, IFramebufferSurface, IX11WindowSurface
    {
        readonly byte[] _pixels;

        public FakeX11Surface(IntPtr display, IntPtr window, IntPtr visualId, PixelSize size)
        {
            Display = display;
            Window = window;
            VisualId = visualId;
            Size = size;
            _pixels = new byte[size.Width * size.Height * 4];
        }

        public IntPtr Display { get; }
        public IntPtr Window { get; }
        public IntPtr VisualId { get; }

        public override PixelSize Size { get; }
        public override double Scale => 1;

        public ILockedFramebuffer Lock() => new Locked(_pixels, Size);

        sealed class Locked : ILockedFramebuffer
        {
            readonly GCHandle _handle;

            public Locked(byte[] pixels, PixelSize size)
            {
                _handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                Size = size;
            }

            public IntPtr Address => _handle.AddrOfPinnedObject();
            public PixelSize Size { get; }
            public int RowBytes => Size.Width * 4;
            public PixelFormat Format => PixelFormat.Rgba8888;
            public void Dispose() => _handle.Free();
        }
    }

    static class X11TestInterop
    {
        [DllImport("libX11.so.6")] internal static extern IntPtr XOpenDisplay(string? name);
        [DllImport("libX11.so.6")] internal static extern int XCloseDisplay(IntPtr display);
        [DllImport("libX11.so.6")] internal static extern IntPtr XDefaultRootWindow(IntPtr display);
    }
}
