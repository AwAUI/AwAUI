using System;
using AwAUI.Graphics;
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

    [Theory]
    [InlineData(2560, 1440, 2560, 2560, 1120, 320)]
    [InlineData(1715, 964, 1715, 1715, 751, 213)]
    [InlineData(1280, 768, 1280, 1280, 512, 256)]
    [InlineData(256, 144, 256, 256, 112, 32)]
    public void Issue318_landscape_window_with_square_egl_query_reproduces_old_shift_and_fixes_with_presentation_region(
        int windowW,
        int windowH,
        int eglW,
        int eglH,
        int legacyShiftRows,
        int legacyVisibleRows)
    {
        var texSize = new PixelSize(windowW, windowH);
        var eglSize = new PixelSize(eglW, eglH);

        // 1. 复现未提供有效呈现区域时的旧模型（以 EGL 查询高度顶端对齐）：
        //    目的 Y 边界为 eglH -> (eglH - windowH)，与 [0, windowH) 仅相交 legacyVisibleRows 行，下方 legacyShiftRows 行全黑。
        var legacyRect = GlesCoordinates.ResolvePresentationRect(texSize, eglSize, hostRegion: null);
        Assert.Equal(new PixelRect(0, 0, eglW, eglH), legacyRect);
        var (legacySrc, legacyDst) = GlesCoordinates.PresentBlitRects(windowW, windowH, legacyRect);
        Assert.Equal((0, 0, windowW, windowH), (legacySrc.X0, legacySrc.Y0, legacySrc.X1, legacySrc.Y1));
        Assert.Equal((0, eglH, windowW, legacyShiftRows), (legacyDst.X0, legacyDst.Y0, legacyDst.X1, legacyDst.Y1));
        Assert.Equal(legacyVisibleRows, Math.Min(windowH, legacyDst.Y0) - Math.Max(0, legacyDst.Y1));

        // 2. 修复路径：宿主 / OhosSurface 提供有效呈现区域 (0, 0, windowW, windowH)（GL 左下角原点）：
        //    不走直出（因 EGL 查询尺寸 != 目标尺寸），但 blit 目的 Y 边界为 windowH -> 0，整窗 100% 可见、零黑行。
        var region = new SurfacePresentationRegion(new PixelRect(0, 0, windowW, windowH), SurfaceOrigin.BottomLeft, clampToSurface: true);
        Assert.False(GlesCoordinates.CanUseDirectFramebuffer(texSize, eglSize, region));

        var resolved = GlesCoordinates.ResolvePresentationRect(texSize, eglSize, region);
        Assert.Equal(new PixelRect(0, 0, windowW, windowH), resolved);
        var (src, dst) = GlesCoordinates.PresentBlitRects(windowW, windowH, resolved);
        Assert.Equal((0, 0, windowW, windowH), (src.X0, src.Y0, src.X1, src.Y1));
        Assert.Equal((0, windowH, windowW, 0), (dst.X0, dst.Y0, dst.X1, dst.Y1));
    }

    [Theory]
    [InlineData(2560, 1440)] // 正常横向
    [InlineData(1440, 2560)] // 正常竖向
    [InlineData(1080, 2340)] // 常规手机竖屏
    [InlineData(2560, 2560)] // 真实方形窗口
    [InlineData(256, 256)]   // 小方形窗口
    public void Matched_normal_portrait_landscape_and_square_surfaces_keep_direct_framebuffer_path(int width, int height)
    {
        var size = new PixelSize(width, height);
        var ohosDefaultRegion = new SurfacePresentationRegion(new PixelRect(0, 0, width, height), SurfaceOrigin.BottomLeft, clampToSurface: true);

        Assert.True(GlesCoordinates.CanUseDirectFramebuffer(size, size, hostRegion: null));
        Assert.True(GlesCoordinates.CanUseDirectFramebuffer(size, size, ohosDefaultRegion));
        Assert.True(GlesCoordinates.CanUseDirectFramebuffer(size, default, ohosDefaultRegion));

        var resolved = GlesCoordinates.ResolvePresentationRect(size, size, ohosDefaultRegion);
        Assert.Equal(new PixelRect(0, 0, width, height), resolved);
        var (src, dst) = GlesCoordinates.PresentBlitRects(width, height, resolved);
        Assert.Equal((0, 0, width, height), (src.X0, src.Y0, src.X1, src.Y1));
        Assert.Equal((0, height, width, 0), (dst.X0, dst.Y0, dst.X1, dst.Y1));
    }

    [Fact]
    public void Presentation_region_supports_top_left_bottom_left_clamping_and_subrects()
    {
        // 1. 宿主显式声明 TopLeft 原点（例如真正顶裁剪的 2560x2560 底层表面，可见区在顶部 2560x1440）
        var topCropped = new SurfacePresentationRegion(new PixelRect(0, 0, 2560, 1440), SurfaceOrigin.TopLeft, clampToSurface: true);
        var glTopCropped = GlesCoordinates.ResolvePresentationRect(new PixelSize(2560, 1440), new PixelSize(2560, 2560), topCropped);
        Assert.Equal(new PixelRect(0, 1120, 2560, 1440), glTopCropped);
        var (_, dstTopCropped) = GlesCoordinates.PresentBlitRects(2560, 1440, glTopCropped);
        Assert.Equal((0, 2560, 2560, 1120), (dstTopCropped.X0, dstTopCropped.Y0, dstTopCropped.X1, dstTopCropped.Y1));

        // 2. TopLeft 原点的任意子矩形 (100, 50, 800, 600) 映射到 1920x1080 默认帧缓冲：glY = 1080 - 650 = 430
        var subTopLeft = new SurfacePresentationRegion(new PixelRect(100, 50, 800, 600), SurfaceOrigin.TopLeft, clampToSurface: true);
        Assert.False(GlesCoordinates.CanUseDirectFramebuffer(new PixelSize(800, 600), new PixelSize(800, 600), subTopLeft));
        var glSubTopLeft = GlesCoordinates.ResolvePresentationRect(new PixelSize(800, 600), new PixelSize(1920, 1080), subTopLeft);
        Assert.Equal(new PixelRect(100, 430, 800, 600), glSubTopLeft);
        var (srcSub, dstSub) = GlesCoordinates.PresentBlitRects(800, 600, glSubTopLeft);
        Assert.Equal((0, 0, 800, 600), (srcSub.X0, srcSub.Y0, srcSub.X1, srcSub.Y1));
        Assert.Equal((100, 1030, 900, 430), (dstSub.X0, dstSub.Y0, dstSub.X1, dstSub.Y1));

        // 3. BottomLeft 原点的偏移子矩形 (16, 32, 1280, 720)
        var subBottomLeft = new SurfacePresentationRegion(new PixelRect(16, 32, 1280, 720), SurfaceOrigin.BottomLeft, clampToSurface: true);
        Assert.False(GlesCoordinates.CanUseDirectFramebuffer(new PixelSize(1280, 720), new PixelSize(1280, 720), subBottomLeft));
        var glSubBl = GlesCoordinates.ResolvePresentationRect(new PixelSize(1280, 720), new PixelSize(2560, 1440), subBottomLeft);
        Assert.Equal(new PixelRect(16, 32, 1280, 720), glSubBl);
        var (_, dstSubBl) = GlesCoordinates.PresentBlitRects(1280, 720, glSubBl);
        Assert.Equal((16, 752, 1296, 32), (dstSubBl.X0, dstSubBl.Y0, dstSubBl.X1, dstSubBl.Y1));

        // 4. 底层表面小于目标尺寸的过渡帧（如窗口从 1080x1200 放大到 1080x2400，旧 EGL 仍报 1080x1200）：
        //    clampToSurface=true 钳制到 1080x1200，保证源图顶部 1200 行 1:1 落在可见区，不上移截断。
        var clampedGrow = new SurfacePresentationRegion(new PixelRect(0, 0, 1080, 2400), SurfaceOrigin.BottomLeft, clampToSurface: true);
        var glClampedGrow = GlesCoordinates.ResolvePresentationRect(new PixelSize(1080, 2400), new PixelSize(1080, 1200), clampedGrow);
        Assert.Equal(new PixelRect(0, 0, 1080, 1200), glClampedGrow);
        var (srcGrow, dstGrow) = GlesCoordinates.PresentBlitRects(1080, 2400, glClampedGrow);
        Assert.Equal((0, 0, 1080, 1200), (srcGrow.X0, srcGrow.Y0, srcGrow.X1, srcGrow.Y1));
        Assert.Equal((0, 1200, 1080, 0), (dstGrow.X0, dstGrow.Y0, dstGrow.X1, dstGrow.Y1));

        // 5. 宿主确知查询值低估实际缓冲时，clampToSurface=false 允许按显式区域完整呈现。
        var unclamped = new SurfacePresentationRegion(new PixelRect(0, 0, 1440, 2560), SurfaceOrigin.BottomLeft, clampToSurface: false);
        var glUnclamped = GlesCoordinates.ResolvePresentationRect(new PixelSize(1440, 2560), new PixelSize(1440, 1440), unclamped);
        Assert.Equal(new PixelRect(0, 0, 1440, 2560), glUnclamped);

        // 6. 空或完全越界区域返回空 blit，避免非法坐标。
        var emptyRegion = new SurfacePresentationRegion(default, SurfaceOrigin.BottomLeft);
        Assert.False(GlesCoordinates.CanUseDirectFramebuffer(new PixelSize(100, 100), new PixelSize(100, 100), emptyRegion));
        var glEmpty = GlesCoordinates.ResolvePresentationRect(new PixelSize(100, 100), new PixelSize(100, 100), emptyRegion);
        Assert.True(glEmpty.IsEmpty);
        var (srcEmpty, dstEmpty) = GlesCoordinates.PresentBlitRects(100, 100, glEmpty);
        Assert.Equal((0, 0, 0, 0), (srcEmpty.X0, srcEmpty.Y0, srcEmpty.X1, srcEmpty.Y1));
        Assert.Equal((0, 0, 0, 0), (dstEmpty.X0, dstEmpty.Y0, dstEmpty.X1, dstEmpty.Y1));
    }

    [Fact]
    public void Swapchain_recreates_at_most_once_when_ohos_egl_query_persists_as_square()
    {
        var nativeWindow = new IntPtr(0xBEEF);
        var eglSurface = new IntPtr(0xCAFE);
        var landscape = new PixelSize(2560, 1440);
        var squareQuery = new PixelSize(2560, 2560);

        // 首次检测到 2560x2560 != 2560x1440 时尝试重建一次
        Assert.True(GlesSwapchain.ShouldRecreateWindowSurface(
            nativeWindow, nativeWindow, eglSurface,
            recreateOnResize: true, resizePending: false,
            targetSize: landscape, queriedSurfaceSize: squareQuery, lastRecreatedForSize: default));

        // 重建后若驱动仍报 2560x2560，稳态帧绝不死循环重建
        Assert.False(GlesSwapchain.ShouldRecreateWindowSurface(
            nativeWindow, nativeWindow, eglSurface,
            recreateOnResize: true, resizePending: false,
            targetSize: landscape, queriedSurfaceSize: squareQuery, lastRecreatedForSize: landscape));

        // 横竖屏切换到 1440x2560 时再次重建
        var portrait = new PixelSize(1440, 2560);
        Assert.True(GlesSwapchain.ShouldRecreateWindowSurface(
            nativeWindow, nativeWindow, eglSurface,
            recreateOnResize: true, resizePending: true,
            targetSize: portrait, queriedSurfaceSize: squareQuery, lastRecreatedForSize: default));
    }
}
