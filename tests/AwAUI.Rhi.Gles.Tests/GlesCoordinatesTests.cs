using System;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>
/// GLES 坐标换算。核心约定：逻辑行号 == GL 纹理 / FBO 行号，所以 FBO 上的绘制、裁剪与回读都不翻转，
/// 只有把交换链纹理画进窗口默认帧缓冲时目标矩形上下互换。
/// </summary>
public class GlesCoordinatesTests
{
    [Fact]
    public void Present_blit_flips_the_destination_rect()
    {
        var destination = GlesCoordinates.PresentBlitDestination(320, 200);
        Assert.Equal(0, destination.X0);
        Assert.Equal(200, destination.Y0);
        Assert.Equal(320, destination.X1);
        Assert.Equal(0, destination.Y1);

        var source = GlesCoordinates.PresentBlitSource(320, 200);
        Assert.Equal(0, source.X0);
        Assert.Equal(0, source.Y0);
        Assert.Equal(320, source.X1);
        Assert.Equal(200, source.Y1);
    }

    [Fact]
    public void Scissor_intersects_and_clamps_to_the_target()
    {
        var size = new PixelSize(100, 50);
        Assert.Equal(new PixelRect(10, 10, 30, 20), GlesCoordinates.Scissor(new PixelRect(10, 10, 30, 20), size));
        Assert.Equal(new PixelRect(80, 40, 20, 10), GlesCoordinates.Scissor(new PixelRect(80, 40, 50, 50), size));
        Assert.Equal(new PixelRect(0, 0, 100, 50), GlesCoordinates.Scissor(new PixelRect(-10, -10, 500, 500), size));
    }

    [Fact]
    public void Scissor_of_a_disjoint_rect_is_empty()
    {
        var rect = GlesCoordinates.Scissor(new PixelRect(200, 200, 10, 10), new PixelSize(100, 50));
        Assert.True(rect.IsEmpty);
        Assert.Equal(0, rect.Width);
        Assert.Equal(0, rect.Height);
    }

    [Fact]
    public void Scissor_of_an_empty_target_is_empty()
    {
        Assert.True(GlesCoordinates.Scissor(new PixelRect(0, 0, 10, 10), default).IsEmpty);
    }

    [Fact]
    public void Readback_intersects_with_the_texture()
    {
        Assert.Equal(new PixelRect(2, 3, 4, 5), GlesCoordinates.Readback(new PixelRect(2, 3, 4, 5), new PixelSize(16, 16)));
        Assert.Equal(new PixelRect(12, 12, 4, 4), GlesCoordinates.Readback(new PixelRect(12, 12, 100, 100), new PixelSize(16, 16)));
        Assert.True(GlesCoordinates.Readback(new PixelRect(20, 20, 4, 4), new PixelSize(16, 16)).IsEmpty);
    }

    [Fact]
    public void Fragment_y_is_already_in_logical_device_pixels()
    {
        // 顶点着色器把逻辑 y=0 放在 FBO 第 0 行，所以 gl_FragCoord.y 与逻辑 y 同向，只需加上目标原点
        Assert.Equal(10.5f, GlesCoordinates.LogicalPixelY(0.5f, 10f));
        Assert.Equal(20.25f, GlesCoordinates.LogicalPixelY(0.25f, 20f));
    }

    [Fact]
    public void First_instance_offset_uses_the_instance_stride()
    {
        Assert.Equal(100, GlesCoordinates.FirstInstanceByteOffset(100, 0));
        Assert.Equal(100 + 3 * 176, GlesCoordinates.FirstInstanceByteOffset(100, 3));
        Assert.Equal(2 * 176, GlesCoordinates.FirstInstanceByteOffset(0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => GlesCoordinates.FirstInstanceByteOffset(0, -1));
    }

    [Fact]
    public void Viewport_is_the_whole_attachment()
    {
        Assert.Equal(new PixelRect(0, 0, 64, 32), GlesCoordinates.Viewport(new PixelSize(64, 32)));
    }

    [Fact]
    public void Instance_stride_matches_the_rhi_contract()
    {
        Assert.Equal(176, GpuQuadInstance.SizeInBytes);
        Assert.Equal(GpuQuadInstance.SizeInBytes, GlesShaders.InstanceStride);
    }

    [Fact]
    public void Present_blit_rects_keep_top_aligned_1_to_1_when_surface_size_mismatches()
    {
        // Issue #5: 纹理与 EGL 默认帧缓冲尺寸暂时不一致时，按 1:1 左上对齐拷贝而非纵向压扁
        var (srcHalf, dstHalf) = GlesCoordinates.PresentBlitRects(1080, 1200, 1080, 2400);
        Assert.Equal(0, srcHalf.X0);
        Assert.Equal(0, srcHalf.Y0);
        Assert.Equal(1080, srcHalf.X1);
        Assert.Equal(1200, srcHalf.Y1);
        Assert.Equal(0, dstHalf.X0);
        Assert.Equal(2400, dstHalf.Y0);
        Assert.Equal(1080, dstHalf.X1);
        Assert.Equal(1200, dstHalf.Y1);

        var (srcTall, dstTall) = GlesCoordinates.PresentBlitRects(1080, 2400, 1080, 1200);
        Assert.Equal(0, srcTall.X0);
        Assert.Equal(0, srcTall.Y0);
        Assert.Equal(1080, srcTall.X1);
        Assert.Equal(1200, srcTall.Y1);
        Assert.Equal(0, dstTall.X0);
        Assert.Equal(1200, dstTall.Y0);
        Assert.Equal(1080, dstTall.X1);
        Assert.Equal(0, dstTall.Y1);
    }

    [Fact]
    public void Swapchain_recreates_egl_surface_on_android_resize_with_same_native_window()
    {
        var nativeWindow = new IntPtr(0x1234);
        var eglSurface = new IntPtr(0x5678);
        var fullSize = new PixelSize(1080, 2400);
        var halfSize = new PixelSize(1080, 1200);

        // Android SurfaceChanged 从 1080x1200 变为 1080x2400 时 ANativeWindow 指针不变，必须重建 EGLSurface
        Assert.True(GlesSwapchain.ShouldRecreateWindowSurface(
            nativeWindow, nativeWindow, eglSurface,
            recreateOnResize: true, resizePending: true,
            targetSize: fullSize, queriedSurfaceSize: halfSize, lastRecreatedForSize: default));

        // 重建完成后尺寸一致不再重建
        Assert.False(GlesSwapchain.ShouldRecreateWindowSurface(
            nativeWindow, nativeWindow, eglSurface,
            recreateOnResize: true, resizePending: false,
            targetSize: fullSize, queriedSurfaceSize: fullSize, lastRecreatedForSize: fullSize));

        // 非 Android 平台若驱动报告的 EGL_WIDTH/EGL_HEIGHT 与目标尺寸不一致，重建一次；若驱动仍钳制则避免死循环
        Assert.True(GlesSwapchain.ShouldRecreateWindowSurface(
            nativeWindow, nativeWindow, eglSurface,
            recreateOnResize: false, resizePending: false,
            targetSize: fullSize, queriedSurfaceSize: halfSize, lastRecreatedForSize: default));
        Assert.False(GlesSwapchain.ShouldRecreateWindowSurface(
            nativeWindow, nativeWindow, eglSurface,
            recreateOnResize: false, resizePending: false,
            targetSize: fullSize, queriedSurfaceSize: halfSize, lastRecreatedForSize: fullSize));
    }
}
